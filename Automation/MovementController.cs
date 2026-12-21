using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.Config;
using Dalamud.Hooking;
using Minerva;
using Minerva.GameSync;

namespace Minerva.Automation;

/// <summary>
/// Steers the character for auto-dodge. With a navmesh backend loaded (Ariadne, else vnavmesh) the route goes to its
/// follower and our hook yields to it. Otherwise the game's walk-input reader ("RMIWalk") is hooked and overridden
/// toward the target: a trimmed clean-room port of BossmodReborn's <c>MovementOverride</c>, reusing its three
/// signatures and input convention.
/// </summary>
public sealed unsafe class MovementController : IMovementController, IDisposable
{
    // Two targets or two corners this close are the same one: a route is re-issued only when it moves by more.
    private const float ArrivalRadius = 0.5f;

    /// <summary>
    /// Waypoint-pass tolerance asked of a path-follower on a dodge route, in yards. Tight, because a loose value cuts
    /// corners that exist to go round an AOE.
    /// </summary>
    private const float DodgeWaypointTolerance = 0.25f;

    private delegate void RMIWalkDelegate(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte bAdditiveUnk);
    private delegate bool RMIWalkIsInputEnabledDelegate(void* self);

    private readonly Configuration config;
    private readonly NavmeshIPC nav;
    private readonly Hook<RMIWalkDelegate>? walkHook;
    private readonly RMIWalkIsInputEnabledDelegate? inputEnabled1;
    private readonly RMIWalkIsInputEnabledDelegate? inputEnabled2;

    private WPos? target;   // current dodge destination, or null when we shouldn't steer
    private WPos? navTarget; // destination last handed to the navmesh, to avoid re-issuing every frame
    private IReadOnlyList<WPos>? navRoute; // and the path that went with it, for the same reason
    private int navStalls;                 // stalls seen on the path currently being walked
    private bool legacyMode; // "legacy" control scheme: movement is relative to the camera, not the character

    /// <summary>Whether the walk-input hook installed. If not, auto-move depends on the navmesh backend.</summary>
    public bool HookInstalled => this.walkHook != null;

    /// <summary>Whether a navmesh backend (Ariadne, else vnavmesh) is present and ready to drive movement.</summary>
    public bool UsingNavmesh => this.config.UseNavmesh && this.nav.Ready();

    /// <summary>Name of the active navmesh backend ("Ariadne" / "vnavmesh"), or null when steering directly.</summary>
    public string? NavmeshBackend => this.UsingNavmesh ? this.nav.ActiveName : null;

    /// <summary>True while we're actively moving the character — either overriding walk input, or the navmesh is following our path.</summary>
    public bool Steering => this.rawSteering || (this.navTarget != null && this.nav.PathRunning() && this.OwnsFollower());

    /// <summary>A route is running in the navmesh follower that Minerva did not issue: a duty runner owns the feet.</summary>
    public bool ForeignPathRunning => FollowerOwnership.Foreign(this.nav.PathRunning(), this.OwnsFollower());

    /// <summary>Yalms left on the path the follower holds, whoever issued it; 0 when idle or the backend cannot say.</summary>
    public float FollowerRemaining => MathF.Max(this.nav.RemainingDistance() ?? 0f, 0f);

    /// <summary>The steer handed to the follower was gone before it could be renewed, short of arrival. Held a second.</summary>
    public bool FollowerTaken => (DateTime.UtcNow - this.steerTakenAt).TotalSeconds < 1d;

    private DateTime steerTakenAt;
    private Vector3 lastSteerAim;

    /// <summary>Does the follower still hold the steer or path we last handed it, or has someone replaced it?</summary>
    private bool OwnsFollower()
    {
        // a path of ours is as long as the one the follower holds; one that replaced it with no more waypoints is not
        var held = this.nav.NumWaypoints();
        var ownRemaining = this.Mode is Mover.NavPath or Mover.NavTravel && GameData.TryLocalPlayerPose(out var here, out _)
            ? FollowerOwnership.Remaining(here, this.issuedPath, held)
            : null;
        return FollowerOwnership.Owns(this.Mode, this.navTarget != null, this.nav.IsSteering(), held, this.issuedWaypoints,
            ownRemaining != null ? this.nav.RemainingDistance() : null, ownRemaining);
    }

    private int issuedWaypoints; // how many waypoints our last path handed the follower
    private List<Vector3>? issuedPath; // and the path itself, as handed over

    /// <summary>Which mover the last MoveTo went through; None after Stop.</summary>
    public Mover Mode { get; private set; }

    /// <summary>The mover is actually driving (see <see cref="Steering"/>).</summary>
    public bool Busy => this.Steering;

    private bool rawSteering; // set on frames the raw override wrote input

    public MovementController(Configuration config)
    {
        this.nav = new NavmeshIPC(() => config.Navmesh);
        this.config = config;
        try
        {
            var enabled1 = Service.SigScanner.ScanText("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C");
            var enabled2 = Service.SigScanner.ScanText("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F");
            this.inputEnabled1 = Marshal.GetDelegateForFunctionPointer<RMIWalkIsInputEnabledDelegate>(enabled1);
            this.inputEnabled2 = Marshal.GetDelegateForFunctionPointer<RMIWalkIsInputEnabledDelegate>(enabled2);

            this.walkHook = Service.GameInterop.HookFromSignature<RMIWalkDelegate>("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D", this.RMIWalkDetour);
            this.walkHook.Enable();
            Service.Log.Information("Minerva: movement controller installed (auto-move available).");
        }
        catch (Exception ex)
        {
            // no hook -> the controller is inert (MoveTo is a no-op). Guidance/radar still work.
            Service.Log.Warning(ex, "Minerva: failed to install movement hook (signature may be outdated). Auto-move disabled; guidance only.");
        }

        Service.GameConfig.UiControlChanged += this.OnConfigChanged;
        this.UpdateLegacyMode();
    }

    /// <summary>Turn to face a direction through the game's own auto-face routine; needs no movement hook.</summary>
    public void Face(Angle direction) => GameData.TryFace(direction.Rad);

    public void MoveTo(WPos target) => this.MoveTo(target, null);

    /// <summary>
    /// Steer toward <paramref name="target"/>, following <paramref name="route"/> on a navmesh backend. The backends
    /// do no pathfinding: given only a destination, the follower walks the straight line through the AOE.
    /// </summary>
    public void MoveTo(WPos target, IReadOnlyList<WPos>? route)
    {
        this.travelPath = null;
        this.target = target;
        var wasSteering = this.Mode == Mover.NavSteer && this.navTarget != null;
        this.Mode = this.UsingNavmesh ? Mover.NavPath : this.HookInstalled ? Mover.Hook : Mover.None;

        // Prefer the navmesh. Re-issue only when the route changes: each Move call clears the follower's waypoints
        // and resets its stall and progress detectors.
        if (this.UsingNavmesh)
        {
            // A route with no bend goes as a steer, re-issued every tick with no waypoint list to fall out of step.
            // A route that bends goes as a path: the corners are the safety.
            var bends = route is { Count: > 1 };
            if (!bends && this.nav.CanSteer && GameData.TryLocalPlayerPose(out var here, out _))
            {
                // the follower stops half a yalm short of what it is steered at; finish the walk (FinalApproach)
                var aim = FinalApproach.Aim(new WPos(here.X, here.Z), target);
                // the follower drops a steer by itself only on arriving (half a yalm); gone from further off, it was taken
                if (wasSteering && this.nav.IsSteering() == false
                    && new Vector2(here.X - this.lastSteerAim.X, here.Z - this.lastSteerAim.Z).LengthSquared() > 1f)
                    this.steerTakenAt = DateTime.UtcNow;
                this.lastSteerAim = new Vector3(aim.X, here.Y, aim.Z);
                this.nav.Steer(this.lastSteerAim);
                this.Mode = Mover.NavSteer;
                this.navTarget = target;
                this.navRoute = route;
                return;
            }

            if (this.RouteChanged(target, route) && GameData.TryLocalPlayerPose(out var pos, out _))
            {
                var path = new List<Vector3>(route?.Count ?? 1);
                if (route is { Count: > 0 })
                {
                    for (var i = 0; i < route.Count; ++i)
                        path.Add(new Vector3(route[i].X, pos.Y, route[i].Z)); // keep the player's Y (ground height)
                }
                else
                {
                    path.Add(new Vector3(target.X, pos.Y, target.Z));
                }

                this.nav.MoveTo(path, DodgeWaypointTolerance);
                this.Mode = Mover.NavPath;
                this.issuedWaypoints = path.Count;
                this.issuedPath = path;
                this.navTarget = target;
                this.navRoute = route;
                this.navStalls = 0; // the follower resets its own count on every Move
            }
        }
        else if (this.navTarget != null)
        {
            // navmesh went away (unloaded / left zone) mid-dodge — stop its path, fall back to the raw hook
            this.nav.Stop();
            this.navTarget = null;
            this.navRoute = null;
        }
    }

    /// <summary>
    /// Is the plan different enough from the one being walked to re-issue? The destination alone is not enough: a new
    /// AOE can bend the route while the far end stays put.
    /// </summary>
    private bool RouteChanged(WPos target, IReadOnlyList<WPos>? route)
    {
        if (this.navTarget is not { } t || !t.AlmostEqual(target, ArrivalRadius))
            return true;
        // a runner's route replaced ours: this move is one the AI did not yield (danger), so it takes the follower back
        if (!this.OwnsFollower())
            return true;
        var prev = this.navRoute;
        if (route is null || prev is null)
            return (route is null) != (prev is null);
        if (route.Count != prev.Count)
            return true;
        for (var i = 0; i < route.Count; ++i)
            if (!route[i].AlmostEqual(prev[i], ArrivalRadius))
                return true;

        // The follower does not recover a path supplied to it: it keeps walking our corners and reports being stuck.
        // Re-issuing hands it a route solved from where the character is.
        var stalls = this.nav.StallCount();
        if (stalls > this.navStalls)
        {
            this.navStalls = stalls;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Walk a quest battle's route, or the mesh's way round a wall. Unlike a dodge route it keeps every point's
    /// height: it crosses stairs and floors. Without a navmesh the raw hook steers at the next point.
    /// </summary>
    public void Travel(IReadOnlyList<Vector3> path)
    {
        if (path.Count == 0)
        {
            this.Stop();
            return;
        }

        var next = new WPos(path[0].X, path[0].Z);
        if (path.Count == 1 && this.nav.CanSteer)
        {
            // one point is a straight walk, which a steer does without a follower to restart every frame
            this.MoveTo(next, null);
            return;
        }

        if (!this.UsingNavmesh)
        {
            this.travelPath = null;
            this.target = next;
            this.Mode = this.HookInstalled ? Mover.Hook : Mover.None;
            return;
        }

        this.target = null;
        this.Mode = Mover.NavTravel;
        // Same route, still being walked or just handed over (the follower takes a moment to start): leave it be.
        // A stall, or a follower that stopped short, gets the route again.
        var stalls = this.nav.StallCount();
        var now = DateTime.UtcNow;
        if (this.travelPath is { } prev && prev.Count == path.Count && prev[0] == path[0] && stalls <= this.navStalls && this.OwnsFollower()
            && (this.nav.PathRunning() || now - this.travelIssuedAt < TravelReissueAfter))
            return;

        this.nav.MoveTo([.. path]);
        this.issuedWaypoints = path.Count;
        this.issuedPath = [.. path];
        this.travelIssuedAt = now;
        this.travelPath = [.. path];
        this.navTarget = new WPos(path[^1].X, path[^1].Z);
        this.navRoute = null;
        this.navStalls = this.nav.StallCount();
    }

    private List<Vector3>? travelPath; // the quest route last handed to the follower
    private DateTime travelIssuedAt;
    private static readonly TimeSpan TravelReissueAfter = TimeSpan.FromSeconds(1);

    public void Stop()
    {
        // a runner's route that replaced ours is not ours to stop; asked before the mode is cleared, which it reads
        var ours = this.navTarget != null && this.OwnsFollower();
        this.Mode = Mover.None;
        this.target = null;
        this.travelPath = null;
        if (this.navTarget != null)
        {
            if (ours)
                this.nav.Stop();
            this.navTarget = null;
            this.navRoute = null;
        }
    }

    private void RMIWalkDetour(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte bAdditiveUnk)
    {
        // always let the game sample real input first, so vanilla movement is untouched when we don't override
        this.walkHook!.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, bAdditiveUnk);

        try
        {
            this.rawSteering = false;

            // yield to a navmesh path-follower (Ariadne or plain vnavmesh) if one is driving — never fight it
            if (this.nav.PathRunning())
                return;

            // only act on the real input-sampling pass (bAdditiveUnk == 0)
            if (bAdditiveUnk != 0 || this.target is not { } dest)
                return;

            // never fight the player: if they're already feeding movement input, defer to them entirely
            if (*sumLeft != 0f || *sumForward != 0f)
                return;

            // respect the game's own "is input allowed right now" gates (cutscenes, occupied states, ...)
            if (this.inputEnabled1 != null && !this.inputEnabled1(self))
                return;
            if (this.inputEnabled2 != null && !this.inputEnabled2(self))
                return;

            if (this.TryComputeMove(dest, out var move))
            {
                *sumLeft = move.X;
                *sumForward = move.Z;
                this.rawSteering = true;
            }
        }
        catch (Exception ex)
        {
            // a fault here would corrupt movement every frame — swallow it and leave vanilla input in place
            Service.Log.Error(ex, "Minerva: movement override faulted; using vanilla input this frame.");
        }
    }

    /// <summary>
    /// Convert a world destination into the game's (left, forward) input pair, which is relative to the
    /// forward-movement direction: the character's facing, or the camera azimuth plus 180° in legacy mode.
    /// </summary>
    private bool TryComputeMove(WPos dest, out WDir move)
    {
        move = default;
        if (!GameData.TryLocalPlayerPose(out var pos3, out var rotation))
            return false;

        var toDest = dest - new WPos(pos3.X, pos3.Z);
        if (toDest.LengthSq() <= FinalApproach.Reached * FinalApproach.Reached)
            return false; // close enough — stop steering so we don't oscillate on the target

        var worldAngle = toDest.Normalized().ToAngle();
        var forward = this.legacyMode && GameData.TryCameraAzimuth(out var azimuth)
            ? new Angle(azimuth + MathF.PI)   // legacy: forward is the camera direction (azimuth + 180°)
            : new Angle(rotation);             // standard: forward is the character's facing
        move = (worldAngle - forward).Normalized().ToDirection();
        return true;
    }

    private void OnConfigChanged(object? sender, ConfigChangeEvent evt) => this.UpdateLegacyMode();

    private void UpdateLegacyMode()
        => this.legacyMode = Service.GameConfig.UiControl.TryGetUInt("MoveMode", out var mode) && mode == 1;

    public void Dispose()
    {
        Service.GameConfig.UiControlChanged -= this.OnConfigChanged;
        if (this.navTarget != null)
            this.nav.Stop();
        this.walkHook?.Dispose();
        this.target = null;
    }
}
