using System;
using System.Collections.Generic;
using System.Numerics;
using Minerva;
using Minerva.GameSync;
using Minerva.Modules;

namespace Minerva.Automation;

/// <summary>
/// Drives the auto-dodge loop: each frame builds <see cref="AIHints"/> for the local player and solves for a safe
/// spot. Moves the character only when auto-dodge is on and a real <see cref="IMovementController"/> is installed.
/// </summary>
public sealed class AIManager
{
    private readonly WorldState world;
    private readonly ModuleManager modules;
    private readonly Configuration config;

    /// <summary>This frame's uptime target, carried into the recorded decision.</summary>
    private ulong uptimeTargetId;

    /// <summary>Whether a walk back to the range band is under way, which decides where it stops.</summary>
    private readonly BandWalk bandWalk = new();
    private readonly WalkAway walkAway = new();
    private readonly IMovementController movement;
    private readonly AIHints hints = new();
    private readonly AutoHints? autoHints;
    private readonly ArenaFootprint footprint = new();

    /// <summary>Party roles from Daedalus; without them every member is Unassigned and role-keyed mechanics do nothing.</summary>
    private readonly DaedalusRosterIPC roster = new();
    private readonly List<WPos> knownVoids = [];
    private readonly KnownGround knownGround = new(); // where anyone has stood: the probe cannot overrule it
    private readonly MeshGroundFeed meshGround = new(); // where the navmesh says the player can walk to (MeshGround.UsedIn)
    private int probeRejectStreak;       // consecutive frames on which the probe rejected a target
    private DateTime probeLastReject;
    private bool floorProbeDistrusted;   // the probe refused every frame on this zone: off until the next one
    private bool floorProbeStoodDown; // so the stand-down log fires on transition, not every frame
    private bool turningForGaze;      // inside a turn episode: the log and the auto-attack stop fire on entry, not per frame
    private int gazeFaceIssues;       // how many times this episode re-issued the facing (a spin shows up as a big number)
    private DateTime gazeTurnStarted;
    private SafeSpot lastSolve;           // the answer the pathfinder last gave, reused while it still stands
    private DateTime lastSolveAt;
    private ulong lastSolveZones;
    private WPos lastSolvePlayer;
    private bool haveLastSolve;
    private Angle gazeTurnFrom;      // facing when the episode opened, so a turn that never happened says so
    private Angle gazeTurnNow;       // facing this frame, for the same reason: EndGazeTurn has no actor to ask
    private ushort voidsZone;
    private WPos? committedTarget;
    private IReadOnlyList<WPos>? committedRoute;   // the way there, as planned when the destination was chosen ...
    private WPos committedFrom;                     // ... from here
    private DateTime committedAt;
    private Positional requestedPositional;
    private DateTime requestedUntil;
    private DateTime holdUntil;
    private WPos standNearPoint;
    private float standNearRange;
    private DateTime standNearUntil;

    // A critical encounter's ground this frame: outside its join circle while waiting to join, its floor when shut out.
    private ShapeDistance? encounterGround;
    private readonly List<GameData.OpenEncounter> openEncounters = [];
    private readonly HashSet<uint> announcedEncounters = []; // open encounters already written to the log, once each
    private DateTime sprintAskedUntil; // DodgeSprint.Holds: an ask for Sprint stands until then
    private readonly StuckWalk stuckWalk = new();
    private readonly StuckDodge stuckDodge = new();
    private readonly MeshWalk meshWalk = new();          // the mesh's way round walls, for walks not dodging anything
    private readonly MeshEscape meshEscape = new();      // the mesh's way out of danger, where no boss module shapes the floor
    private readonly QuestBattle.IQuestNavigation? mesh; // the navmesh's pathfinder, null when not installed

    public SafeSpot Current { get; private set; } = SafeSpot.Stay;

    /// <summary>True while the active module says any action would punish the local player (Pyretic).</summary>
    public bool MustNotAct { get; private set; }

    /// <summary>True while the active module says movement would punish the local player.</summary>
    public bool MustNotMove { get; private set; }

    /// <summary>Where a gaze says to face, when one is active and the current facing is unsafe.</summary>
    public Angle? SafeFacing { get; private set; }

    /// <summary>A gaze is active but every facing is forbidden — worth surfacing rather than hiding.</summary>
    public bool FacingImpossible { get; private set; }

    /// <summary>
    /// True while a gaze constrains facing. Using almost any ability turns the character toward its target, so a
    /// rotation that keeps casting turns it back into the gaze.
    /// </summary>
    public bool FacingConstrained { get; private set; }

    /// <summary>Seconds until acting starts being punished; 0 while it already is, NaN when none is known.</summary>
    public float SecondsUntilMustNotAct { get; private set; } = float.NaN;

    /// <summary>Seconds until movement starts being punished; 0 while it already is, NaN when none.</summary>
    public float SecondsUntilMustNotMove { get; private set; } = float.NaN;

    /// <summary>Seconds until the soonest gaze snapshots facing; NaN when none is pending.</summary>
    public float SecondsUntilGaze { get; private set; } = float.NaN;

    /// <summary>
    /// Seconds the player can stand still and cast; <see cref="float.MaxValue"/> when nothing is pending.
    /// Reads 0 on any frame the dodge is steering the character, whether or not anything is dangerous.
    /// </summary>
    public float MaxCastTime { get; private set; } = float.MaxValue;
    /// <summary>Party roles from Daedalus's LAN roster. Null reads as everyone unassigned.</summary>
    public DaedalusRosterIPC? Roster { get; set; }

    public AIHints Hints => this.hints;
    public bool HasSolution { get; private set; }

    public IMovementController Movement => this.movement;

    public AIManager(WorldState world, ModuleManager modules, Configuration config, IMovementController? movement = null, Minerva.Generation.IShapeResolver? shapes = null, QuestBattle.IQuestNavigation? mesh = null)
    {
        this.world = world;
        this.modules = modules;
        this.config = config;
        this.movement = movement ?? new NullMovementController();
        this.mesh = mesh;
        this.autoHints = shapes != null ? new AutoHints(world, shapes) : null;
    }

    /// <summary>How far around the player the unscripted-content dodge considers, with no arena to go on.</summary>
    private const float TrashHorizon = 30f;

    /// <summary>The game's Heavy debuff: movement speed down by 40%.</summary>
    private const uint HeavyStatus = 14;

    public void Update()
    {
        this.HasSolution = false;
        this.Current = SafeSpot.Stay;
        this.MustNotAct = false;
        this.MustNotMove = false;
        this.SafeFacing = null;
        this.FacingImpossible = false;
        this.FacingConstrained = false;
        this.SecondsUntilMustNotAct = float.NaN;
        this.SecondsUntilMustNotMove = float.NaN;
        this.SecondsUntilGaze = float.NaN;
        this.MaxCastTime = float.MaxValue;
        this.WantSprint = false;
        this.encounterGround = null;

        var module = this.modules.ActiveModule;
        var pc = this.modules.LocalPlayer();
        if (pc == null)
        {
            this.movement.Stop();
            return;
        }

        this.ObserveFootprint(pc);
        this.roster.Update(DateTime.UtcNow);

        // A module loads when its boss exists, often a pack or two early. Until the fight starts or the character is in
        // its arena, this is trash (The Ghimlyt Dark: two packs before the Magitek Colossus).
        if (InCharge(module, pc))
        {
            module.BuildAIHints(this.world.Party.ViewerSlot(pc.InstanceID), pc, this.hints, this.roster.AssignmentFor(this.world.Party, pc));

            // In a field the guess goes on drawing the casts the module does not know (ModuleBase.LeavesToGuess).
            if (this.config.AutoHintsForTrash && this.autoHints is { } guess && (guess.Count != 0 || guess.GazeCount != 0))
            {
                var field = this.modules.ActiveZoneModule;
                bool Known(uint action) => !module!.LeavesToGuess(action) || field?.ReplacesGuess(action) == true;
                guess.AddForbiddenZones(this.hints, Known);
                guess.AddForbiddenDirections(this.hints, pc.Position, Known);
            }

            // A field boss's floor is a circle drawn on open country: the rocks in it are met, not known (StuckDodge).
            if (module!.OpenField)
                this.stuckDodge.Apply(this.hints, this.world.CurrentTime);
        }
        else if (!this.BuildTrashHints(pc))
        {
            // nothing authored and nothing guessable: stay out of the way rather than invent guidance
            this.movement.Stop();
            this.uptimeTargetId = 0ul;
            this.PullTargetId = 0ul;
            this.bandWalk.Reset();
            this.Publish(this.Decide(false, false, default, DodgeReason.None, DodgeBlocker.NoModule, false));
            return;
        }

        // A zone hazard adds to an encounter, so this runs after the boss module and with no boss at all. A quest battle
        // script stands aside while a boss module runs the fight. Contained: a zone module that throws would do so
        // every frame of the visit.
        if (this.modules.ActiveZoneModule is { } zone
            && (zone is not QuestBattle.QuestBattle || this.config.PlaySoloDuties && !InCharge(module, pc)))
        {
            try
            {
                zone.CalculateAIHints(this.world.Party.ViewerSlot(pc.InstanceID), pc, this.hints);
            }
            catch (Exception ex)
            {
                Service.Log.Error(ex, $"Minerva: zone module {zone.GetType().Name} threw building AI hints.");
            }
        }

        // Modules flag invulnerable phases one fight at a time; this covers the ones that do not.
        this.hints.MarkInvincibleByStatus();

        var now = this.world.CurrentTime;

        // Dead: the hints stay built for the radar; the walk state is dropped so a raise starts fresh.
        if (pc.IsDead)
        {
            this.movement.Stop();
            this.uptimeTargetId = 0ul;
            this.PullTargetId = 0ul;
            this.bandWalk.Reset();
            this.committedTarget = null;
            this.committedRoute = null;
            this.stuckWalk.Observe(false, pc.Position, now);
            this.Publish(this.Decide(false, false, default, DodgeReason.None, DodgeBlocker.None, false));
            return;
        }
        this.MustNotAct = this.hints.MustNotAct(now);
        this.MustNotMove = this.hints.MustNotMove(now);
        this.SecondsUntilMustNotAct = Countdown(this.hints.NextMustNotAct(now), now);
        this.SecondsUntilMustNotMove = Countdown(this.hints.NextMustNotMove(now), now);
        this.SecondsUntilGaze = Countdown(this.hints.NextGazeResolve(now), now);
        // Heavy is a real 40% cut (3.6y/s measured against 6.0): at full speed the solve picks unreachable spots.
        var moveSpeed = pc.FindStatus(HeavyStatus) != null ? ArenaPathfinder.DefaultMoveSpeed * 0.6f : ArenaPathfinder.DefaultMoveSpeed;
        this.MaxCastTime = this.hints.MaxCastTime(now, Math.Clamp(this.config.AutoDodgeSafetyMargin, 0f, 10f), moveSpeed);
        // Keep the configured clearance from the AOE edge, so the dodge clears the zone rather than stopping against it.
        var margin = Math.Clamp(this.config.AutoDodgeSafetyMargin, 0f, 10f);
        const float horizon = 5f;
        // The role says what uptime means: scoring a caster against melee reach walks it into the boss.
        // Dodge-only in a solo duty, and for a caster with no group (UptimeTargeting.Walks).
        var soloDuty = GameData.IsSoloDuty(this.world.CurrentCFCID);
        var otherPlayers = this.OtherPlayers(pc);
        // A role-play kit (Hien, Y'shtola) decides the role by its reach, and its solo duty is not dodge-only.
        var kit = this.hints.RoleplayKitRange > 0f;
        var role = UptimeTargeting.KitRole(pc.Role, this.hints.RoleplayKitRange);
        // A quest battle script walks to what it has to fight, ranged roles too: a mob out of cast range is never
        // pulled. Ranged roles only close in (UptimeTargeting.ApproachOnly): backing off a mob that follows costs casts.
        var questDriven = this.hints.QuestDriven;
        var walks = UptimeTargeting.Walks(role, soloDuty && !kit && !questDriven, otherPlayers + this.NpcPartyMembers());
        var target = walks ? this.UptimeTarget(module, pc) : null;
        this.uptimeTargetId = target?.InstanceID ?? 0ul;
        // Nobody else will start this fight (UptimeTargeting.Pulls): published for the rotation plugin to open on.
        // Never a boss out in the open (ModuleBase.OpenField): those are not Minerva's to start.
        this.PullTargetId = target != null && UptimeTargeting.Pulls(module is { OpenField: false } || questDriven, target.InCombat, otherPlayers, questDriven && !pc.InCombat) ? target.InstanceID : 0ul;
        // The script's walk to the next room, taken when nothing dangerous needs answering; uptime is not walked meanwhile.
        var travel = this.config.PlaySoloDuties && this.hints.QuestTravel is { Count: > 0 } ? this.hints.QuestTravel : null;
        // A direction rather than a place (BossmodReborn's ForcedMovement), taken as a short walk that way.
        if (travel == null && this.hints.ForcedMovement != default)
        {
            var push = this.hints.ForcedMovement.Normalized() * 3f;
            var here = pc.PosRot.XYZ();
            travel = [new Vector3(here.X + push.X, here.Y, here.Z + push.Z)];
        }
        // BandWalk remembers a walk is under way, so crossing back into the band does not end it short of preferred.
        UptimeGoal? goal = null;
        if (this.standNearUntil > now)
        {
            // A rotation's own place to be (a corpse to raise) replaces uptime: a band pulling back toward the boss
            // would put the character out of range mid-cast.
            goal = new UptimeGoal(this.standNearPoint, default, this.standNearRange);
            this.bandWalk.Reset();
        }
        else if (travel != null)
        {
            this.bandWalk.Reset();
        }
        else if (UptimeTargeting.InteractGoal(this.hints.InteractWithTarget, soloDuty && !questDriven) is { } interact)
        {
            // Something to click (an Empty Vessel): walk to it; the rotation plugin clicks once in range.
            goal = interact;
            this.uptimeTargetId = this.hints.InteractWithTarget!.InstanceID;
            this.bandWalk.Reset();
        }
        else if (target != null && !this.hints.UptimeHeld)   // a module can hold uptime: dodge only (AIHints.UptimeHeld)
        {
            // The backline does not start a band walk while the boss is moving: walking after each leg of a dash costs casts.
            var settled = this.targetSettle.Settled(target.InstanceID, target.Position, now);
            if (role is not (Role.Tank or Role.Melee) && !settled && !this.bandWalk.Walking)
                goal = null;
            else
                goal = this.bandWalk.Apply(
                    UptimeGoal.For(target, role, UptimeTargeting.PositionalWorthWalking(UptimeTargeting.SideFor(role, this.ActivePositional, InCharge(module, pc) && target == module!.PrimaryActor), target, pc.InstanceID), Math.Clamp(this.config.PositionalArcMarginDeg, 0f, 44f), UptimeTargeting.ApproachOnly(this.BandFor(pc, role, target, InCharge(module, pc)), role, questDriven && soloDuty)),
                    pc.Position,
                    pc.CastInfo != null);
        }
        else
            this.bandWalk.Reset();
        var lead = Math.Clamp(this.config.AutoDodgeClearanceLead, 0f, 5f);

        // The steering branch below cancels a hardcast once this spot is imminent, so the published budget must not
        // offer a cast that would be cancelled (CastBudget). Only where that cancel can happen.
        if (this.config.AutoDodgeEnabled && this.movement is not NullMovementController)
            this.MaxCastTime = CastBudget.Reconcile(
                this.MaxCastTime,
                this.hints.SecondsUntilDangerAt(pc.Position, now, margin),
                horizon + lead);

        // this character's own taste in landing spots, so the party does not dodge as one block (LandingSpread)
        this.hints.LandingSpread = Math.Clamp(this.config.DodgeLandingSpread, 0f, 5f);
        this.hints.LandingSeed = pc.InstanceID;
        this.Current = this.SolveOrReuse(pc, now, horizon, margin, goal, moveSpeed, lead);
        // the hold has to judge safety on the same clock the solve did, or it keeps a target the solve rejected
        this.Current = this.HoldCommitment(pc, now, now.AddSeconds(horizon + lead), margin, moveSpeed, goal);
        this.Current = this.RejectFloorless(pc, this.Current, now, margin, goal, horizon);
        this.Current = this.KeepMoving(pc, now, margin, horizon + lead);
        this.HasSolution = true;
        this.ResolveFacing(pc, now.AddSeconds(horizon));

        // a stand-still punisher outranks the dodge: moving is what kills you, so hold position
        if (this.MustNotMove)
        {
            this.Publish(this.Decide(this.Current.NeedToMove, this.Current.Found, this.Current.Target,
                this.ReasonFor(pc, goal, now.AddSeconds(horizon + lead), margin), DodgeBlocker.MustNotMove, false));
            this.Current = SafeSpot.Stay;
            this.movement.Stop();
            return;
        }

        // steering is opt-in and only meaningful with a real controller installed
        var steering = this.config.AutoDodgeEnabled && this.Current.NeedToMove && this.Current.Found;

        // Where no boss module shapes the floor, the navmesh is asked for the way out: the solve's nearest safe spot may
        // be behind a wall. A boss out in the open shapes none either: its floor is the FATE's circle, rocks and all (Ovni).
        var openGround = module is null or { OpenField: true };
        IReadOnlyList<Vector3>? escape = null;
        var escaping = this.config.AutoDodgeEnabled && this.Current.NeedToMove && openGround && this.mesh != null
            && this.movement is MovementController { UsingNavmesh: true }
            && this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin);
        if (escaping)
        {
            escape = this.meshEscape.Route(this.hints, pc.PosRot.XYZ(), this.Current.Found ? this.Current.Target : null, now, now.AddSeconds(horizon + lead),
                margin, moveSpeed, this.mesh!.Pathfind);
            if (this.meshEscape.Verdict is { } verdict)
                Service.Log.Information($"Minerva: {pc.Name} at ({pc.Position.X:0.0},{pc.Position.Z:0.0}): {verdict}.");
            steering |= escape != null;
        }
        else
            this.meshEscape.Reset();

        // Stunned, asleep, bound or petrified: the game ignores movement input. The facing is left alone: a gaze still
        // resolves while stunned.
        var incapacitated = steering && Incapacitation.Blocking(pc) != null;
        if (incapacitated)
            steering = false;

        // A hold says the character is out of position on purpose (a healer at a corpse for a raise), so it is not
        // steered back to uptime mid-cast. Only uptime movement yields: danger underfoot ignores the hold.
        var held = false;
        if (steering && this.HoldActive && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            held = true;
        }

        // A duty runner walking a route of its own owns the feet; only danger takes them back. The same terms as a hold.
        var runnerPath = this.movement.ForeignPathRunning;
        var yieldedToRunner = false;
        if (steering && runnerPath && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            yieldedToRunner = true;
        }

        // A walk that does not move the character (StuckWalk): uptime and positional walks stand down for a moment, so
        // the cast budget comes back. Danger still moves.
        var stuck = false;
        if (steering && this.stuckWalk.StandingDown(now) && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            stuck = true;
        }

        // BossmodReborn stops all movement for the last half second of a gaze: a step turns the character
        // along its walk, and no facing survives that (Ahead of the Competition's Holy Sphere).
        var gazeHold = false;
        if (steering && GazeHold.Holds(this.SecondsUntilGaze))
        {
            steering = false;
            gazeHold = true;
        }

        // Movement written below the input layer cannot interrupt a hardcast. Lethal ground cancels the cast; otherwise
        // the dodge waits. A character well out of its band (BandWalk.CastSlack) keeps steering: the zeroed cast budget
        // stops the next cast, and the walk begins when this one finishes.
        var casting = false;
        if (steering && pc.CastInfo != null && this.movement is not NullMovementController)
        {
            if (this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
                GameData.CancelCast();
            else if (!this.bandWalk.MayStartDuringCast)
            {
                steering = false;
                casting = true;

                // A move the fight asks for lets this cast finish but starts no other; otherwise the budget offers the
                // next cast and the step never comes (The Will of the Moon's safe middle).
                if (this.hints.Misplaced(pc.Position) || this.hints.SecondsUntilDangerAt(pc.Position, now, margin) <= DoomedGroundSeconds)
                    this.MaxCastTime = 0f;
            }
        }

        // A hard cast cannot begin while the character is being walked, so the budget is zero. Only with a real
        // controller: the null one never moves anyone.
        if (steering && this.movement is not NullMovementController)
            this.MaxCastTime = 0f;

        // The quest battle's walk, when nothing else needs a move. It waits for a cast to finish and starts no new one.
        var travelling = false;
        if (!steering && travel != null && this.config.AutoDodgeEnabled && this.movement is not NullMovementController
            && !this.Current.NeedToMove && !this.HoldActive && !runnerPath && !GazeHold.Holds(this.SecondsUntilGaze)
            && Incapacitation.Blocking(pc) == null && !GameData.Occupied())
        {
            this.MaxCastTime = 0f;
            travelling = pc.CastInfo == null;
        }

        // A walk that is not a dodge is a straight line that knows no walls (a rock in Eureka Anemos): take the mesh's
        // route when that is clear. Dodges keep their own route: the mesh knows nothing of the AOEs.
        var reason = this.ReasonFor(pc, goal, now.AddSeconds(horizon + lead), margin);
        var meshEligible = steering && this.mesh != null && this.movement is MovementController { UsingNavmesh: true }
            && this.Current.Route is not { Count: > 1 }
            && reason is DodgeReason.Uptime or DodgeReason.Positional or DodgeReason.Positioning;
        IReadOnlyList<Vector3>? meshRoute = null;
        if (meshEligible)
        {
            meshRoute = this.meshWalk.Route(pc.PosRot.XYZ(), this.Current.Target, now, this.mesh!.Pathfind);
            if (meshRoute != null && !MeshWalk.Clear(this.hints, pc.Position, meshRoute, now, margin, moveSpeed))
                meshRoute = null;
        }

        // A dodge that does not move the character (StuckDodge): the heading is a wall, and the next solve goes another way.
        // Only with no boss module or a boss out in the open: inside an arena a character that will not move is more
        // likely held by the fight (Ogbunabali's sand) than by a wall.
        var blocked = this.stuckDodge.Observe(steering && this.movement.Busy && openGround && reason is DodgeReason.Danger or DodgeReason.Clearing,
            pc.Position, escape != null ? new WPos(escape[0].X, escape[0].Z) : this.Current.Steer, now);
        if (blocked || (this.stuckDodge.Stalled && escaping && escape == null))
        {
            // Blocked: a mesh route is asked again from here. Stalled with no new block: the mesh is asked in place of the
            // solve's steer, but a stalled mesh route is left alone, since asking from the same spot gives the same.
            this.meshEscape.Replan(solveStalled: !blocked);
            var then = blocked ? $"that heading is blocked for {StuckDodge.BlockSeconds}s ({this.stuckDodge.Count} blocked)" : "the navmesh's own way out is asked for";
            Service.Log.Information($"Minerva: the dodge to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckDodge.NoProgressSeconds}s at ({pc.Position.X:0.0},{pc.Position.Z:0.0}); {then}.");
        }

        if (this.stuckWalk.Observe(steering && this.movement is not NullMovementController, pc.Position, now))
        {
            // A straight walk that stuck is asked of the mesh once before it stands down.
            if (meshEligible && meshRoute == null && this.meshWalk.Replan())
            {
                this.stuckWalk.Resume();
                Service.Log.Information($"Minerva: the walk to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckWalk.NoProgressSeconds}s; asking the navmesh for a way round from ({pc.Position.X:0.0},{pc.Position.Z:0.0}).");
            }
            else
                Service.Log.Information($"Minerva: the walk to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckWalk.NoProgressSeconds}s; uptime walks stand down for {StuckWalk.StandDownSeconds}s so the rotation can cast.");
        }

        if (steering)
            this.LogWalkAway(pc, escape ?? meshRoute, escape != null ? DodgeReason.Danger : reason, margin, now);

        if (steering && escape != null)
            this.movement.Travel(escape);
        else if (steering && meshRoute != null)
            this.movement.Travel(meshRoute);
        else if (steering)
            // Steer is this frame's heading for direct driving; Route is the whole path for a navmesh follower.
            this.movement.MoveTo(this.Current.Steer, this.Current.Route);
        else if (travelling)
            this.movement.Travel(travel!);
        else
            this.movement.Stop();

        if (travelling)
        {
            var next = travel![0];
            this.Publish(this.Decide(true, true, new WPos(next.X, next.Z), DodgeReason.Travel, DodgeBlocker.None, true));
            return;
        }

        var blocker = steering ? DodgeBlocker.None
            : !this.config.AutoDodgeEnabled ? DodgeBlocker.AutoDodgeOff
            : held ? DodgeBlocker.Hold
            : yieldedToRunner ? DodgeBlocker.RunnerPath
            : stuck ? DodgeBlocker.Stuck
            : gazeHold ? DodgeBlocker.Gaze
            : casting ? DodgeBlocker.Casting
            : incapacitated ? DodgeBlocker.Incapacitated
            : this.movement is NullMovementController or MovementController { HookInstalled: false, UsingNavmesh: false } ? DodgeBlocker.NoController
            : DodgeBlocker.None;

        // Out of ground that fires before walking can clear it: ask the rotation plugin for Sprint (DodgeSprint).
        var dodging = steering && this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin);
        this.WantSprint = DodgeSprint.Holds(
            dodging && DodgeSprint.Wanted(escape != null ? RouteLength(pc.Position, escape) : DodgeSprint.EscapeDistance(pc.Position, this.Current), this.hints.SecondsUntilDangerAt(pc.Position, now, margin), moveSpeed),
            dodging, now, ref this.sprintAskedUntil);

        if (escape != null)
            this.Publish(this.Decide(true, true, new WPos(escape[^1].X, escape[^1].Z), DodgeReason.Danger, blocker, steering));
        else
            this.Publish(this.Decide(this.Current.NeedToMove, this.Current.Found, this.Current.Target, reason, blocker, steering));
    }

    /// <summary>One line when a walk starts to lead away from the character's own target: where to, why, and from what.</summary>
    private void LogWalkAway(Actor pc, IReadOnlyList<Vector3>? route, DodgeReason reason, float margin, DateTime now)
    {
        if (this.world.Actors.Find(pc.TargetID) is not { Type: ActorType.Enemy, IsDeadOrDestroyed: false } target)
            return;
        var aim = route != null ? new WPos(route[0].X, route[0].Z) : this.Current.Steer;
        if (!this.walkAway.Observe(pc.Position, aim, target.Position, now))
            return;
        var end = route != null ? new WPos(route[^1].X, route[^1].Z) : this.Current.Target;
        var casts = this.autoHints?.Covering(pc.Position, margin, now);
        Service.Log.Information($"Minerva: walking {pc.Name} away from {target.Name}, ({pc.Position.X:0.0},{pc.Position.Z:0.0}) to ({end.X:0.0},{end.Z:0.0}), "
            + $"{(pc.Position - target.Position).Length():0.0}y to {(end - target.Position).Length():0.0}y from it: {reason}, "
            + $"{(string.IsNullOrEmpty(casts) ? "no guessed attack here" : casts)}; {(this.hints.WalkableGround == null ? "any ground" : this.hints.WalkableMesh != null ? "navmesh ground" : "footprints only")}.");
    }

    private static float RouteLength(WPos from, IReadOnlyList<Vector3> route)
    {
        var total = 0f;
        foreach (var p in route)
        {
            var q = new WPos(p.X, p.Z);
            total += (q - from).Length();
            from = q;
        }
        return total;
    }

    /// <summary>
    /// The dodge needs Sprint: the way out is longer than walking covers before the ground here fires.
    /// Published as <c>Minerva.Hints.WantSprint</c>.
    /// </summary>
    public bool WantSprint { get; private set; }

    private DodgeDecision published;
    private float foreignRemaining; // what another plugin's path had left when it was first seen (DodgeDecision.ForeignRemaining)

    // the facing half of the decision rides along: whether a gaze was up and whether Minerva answered it
    private DodgeDecision Decide(bool needToMove, bool found, WPos target, DodgeReason reason, DodgeBlocker blocker, bool steering)
    {
        // read once when the path appears and held while it runs, so a walk writes one line and not one a frame
        var foreign = this.movement.ForeignPathRunning;
        if (!foreign)
            this.foreignRemaining = 0f;
        else if (!this.published.ForeignPath)
            this.foreignRemaining = MathF.Round(this.movement.FollowerRemaining);
        return new(needToMove, found, target, reason, blocker, steering)
        {
            ForeignPath = foreign,
            FollowerTaken = this.movement.FollowerTaken,
            ForeignRemaining = this.foreignRemaining,
            GazeUp = this.FacingConstrained,
            Turning = this.SafeFacing != null && this.config.AutoFaceGazes,
            Mover = this.movement.Mode,
            MoverBusy = this.movement.Busy,
            UptimeTargetID = this.uptimeTargetId,
            UptimeTargetKnown = true,
            Sprint = this.WantSprint,
        };
    }

    /// <summary>Put the decision into the op stream when it changes, so a recording carries what the dodge chose.</summary>
    private void Publish(DodgeDecision decision)
    {
        if (decision == this.published)
            return;
        this.published = decision;
        this.world.Execute(new OpDodgeDecision(decision));
    }

    /// <summary>The one-word reason for this frame's move, derived the way the solver ranks things.</summary>
    private DodgeReason ReasonFor(Actor pc, UptimeGoal? goal, DateTime deadline, float margin)
    {
        if (!this.Current.NeedToMove)
            return DodgeReason.None;
        if (!this.Current.Found)
            return DodgeReason.NoSafeSpot;
        // standing on ground that will fire, though not yet: the move is a step off it, not a dodge
        if (!this.hints.InImminentDanger(pc.Position, deadline, margin)
            && this.hints.SecondsUntilDangerAt(pc.Position, this.world.CurrentTime, margin) <= 30f)
            return DodgeReason.Clearing;
        if (this.hints.InImminentDanger(pc.Position, deadline, margin))
            return DodgeReason.Danger;
        if (this.hints.Misplaced(pc.Position))
            return DodgeReason.Positioning;
        if (goal is { } g)
        {
            if ((pc.Position - g.Target).Length() > g.Range)
                return DodgeReason.Uptime;
            if (!g.Satisfied(pc.Position))
                return DodgeReason.Positional;
        }
        return DodgeReason.Uptime;
    }

    /// <summary>
    /// Instance IDs the active module wants attacked first, best first. Empty when the module raised no enemy's
    /// priority: the consumer then keeps its own targeting.
    /// </summary>
    public ulong[] PriorityTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            // Among equals: the player's own target first, then the nearest (Ogre's Wisps race to the boss).
            var pc = this.world.Party.Player();
            var at = pc?.Position ?? this.hints.PlayerPosition;
            var own = pc?.TargetID ?? 0ul;
            var live = new List<(ulong id, int prio, bool own, float distance)>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority > 0)
                    live.Add((e.Actor.InstanceID, e.Priority, e.Actor.InstanceID == own, (e.Actor.Position - at).Length() - e.Actor.HitboxRadius));
            live.Sort(static (a, b) => a.prio != b.prio ? b.prio.CompareTo(a.prio) : a.own != b.own ? b.own.CompareTo(a.own) : a.distance.CompareTo(b.distance));
            var result = new ulong[live.Count];
            for (var i = 0; i < live.Count; ++i)
                result[i] = live[i].id;
            return result;
        }
    }

    /// <summary>Instance IDs to attack only once nothing better is left: legal to hit, merely wasteful.</summary>
    public ulong[] DeprioritizedTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var ids = new List<ulong>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority < 0 && e.Priority > AIHints.Enemy.PriorityInvincible)
                    ids.Add(e.Actor.InstanceID);
            return [.. ids];
        }
    }

    /// <summary>Instance IDs the module says must NOT be attacked — invincible, or forbidden outright.</summary>
    public ulong[] ForbiddenTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var bad = new List<ulong>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority <= AIHints.Enemy.PriorityInvincible)
                    bad.Add(e.Actor.InstanceID);
            return [.. bad];
        }
    }

    /// <summary>Party slots carrying something the fight wants cleansed.</summary>
    public int[] CleanseTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var slots = new List<int>();
            for (var i = 0; i < PartyState.MaxSlots; ++i)
                if (this.hints.ShouldCleanse[i])
                    slots.Add(i);
            return [.. slots];
        }
    }

    /// <summary>
    /// Whether a cleanse has been fired at this actor but has not landed, so a party does not throw several at one debuff.
    /// </summary>
    public bool CleansePending(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingDispels.Count > 0;

    /// <summary>
    /// The actions a quest battle's role-play character should use now, best first, for the rotation plugin to press.
    /// Empty outside a role-play fight.
    /// </summary>
    public (uint ActionId, ulong TargetId, float Priority, Vector3 TargetPos, float FacingRad)[] RoleplayActions
        => this.HasSolution ? QuestBattle.RoleplayRequests.From(this.hints.ActionsToExecute, this.hints.QuestDriven, this.hints.RoleplayKitRange > 0f ? this.world.Client.DutyActions : null) : [];

    /// <summary>Instance ID of the one thing the fight wants attacked, or 0. Outranks priorities.</summary>
    public ulong ForcedTargetId => this.HasSolution && this.hints.ForcedTarget is { IsDeadOrDestroyed: false } f ? f.InstanceID : 0uL;

    /// <summary>Instance ID of the boss this character has to pull because nobody else will, or 0.</summary>
    public ulong PullTargetId { get; private set; }

    /// <summary>Instance ID of the object the fight wants interacted with (an Empty Vessel), or 0. The rotation plugin clicks.</summary>
    public ulong InteractTargetId => this.HasSolution && this.hints.InteractWithTarget is { IsDestroyed: false } i ? i.InstanceID : 0uL;

    public ulong[] TargetsToInterrupt => this.Collect(static e => e.ShouldBeInterrupted);

    public ulong[] TargetsToStun => this.Collect(static e => e.ShouldBeStunned);

    private ulong[] Collect(Func<AIHints.Enemy, bool> pick)
    {
        if (!this.HasSolution)
            return [];
        var ids = new List<ulong>();
        foreach (var e in this.hints.PotentialTargets)
            if (pick(e))
                ids.Add(e.Actor.InstanceID);
        return [.. ids];
    }

    /// <summary>Instance ID of the tank who must hand the boss over, or 0 when no swap is due.</summary>
    public ulong TankSwapCurrentTank => this.HasSolution ? this.hints.TankSwapCurrentTank : 0uL;

    /// <summary>Seconds until the swap must be done, or NaN when no swap is due / the timing is unknown.</summary>
    public float SecondsUntilTankSwap
    {
        get
        {
            if (!this.HasSolution || this.hints.TankSwapCurrentTank == 0uL || this.hints.TankSwapBy == default)
                return float.NaN;
            return MathF.Max((float)(this.hints.TankSwapBy - this.world.CurrentTime).TotalSeconds, 0f);
        }
    }

    /// <summary>
    /// Net HP change announced against an actor but not yet applied: negative for damage, 0 when none or the actor
    /// is unknown.
    /// </summary>
    public int PendingHPDifference(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingHPDifference ?? 0;

    /// <summary>An actor's HP once everything announced has landed; below zero means lethal. 0 when the actor is unknown.</summary>
    public int PendingHPRaw(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingHPRaw ?? 0;

    /// <summary>Status ids announced against an actor but not applied yet.</summary>
    public uint[] PendingStatuses(ulong instanceId)
    {
        var a = this.world.Actors.Find(instanceId);
        if (a == null || a.PendingStatuses.Count == 0)
            return [];
        var ids = new uint[a.PendingStatuses.Count];
        for (var i = 0; i < ids.Length; ++i)
            ids[i] = a.PendingStatuses[i].StatusId;
        return ids;
    }

    /// <summary>
    /// Every party member's HP after announced effects land, by party slot; <c>int.MinValue</c> for an empty slot.
    /// The local player is not reliably slot 0.
    /// </summary>
    public int[] PartyPendingHP()
    {
        var res = new int[PartyState.MaxSlots];
        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            var a = this.world.Party.Actor(i);
            res[i] = a != null ? a.PendingHPRaw : int.MinValue;
        }
        return res;
    }

    /// <summary>Seconds until the soonest predicted damage of <paramref name="type"/>, or NaN.</summary>
    private float SecondsUntilDamage(AIHints.PredictedDamageType type)
    {
        if (!this.HasSolution)
            return float.NaN;
        var now = this.world.CurrentTime;
        var soonest = DateTime.MaxValue;
        foreach (var (_, activation, t, _) in this.hints.PredictedDamage)
            if (t == type && activation < soonest)
                soonest = activation;
        return soonest == DateTime.MaxValue ? float.NaN : MathF.Max((float)(soonest - now).TotalSeconds, 0f);
    }

    /// <summary>Seconds until the next raidwide, or NaN.</summary>
    public float SecondsUntilRaidwide => this.SecondsUntilDamage(AIHints.PredictedDamageType.Raidwide);

    /// <summary>
    /// The action announcing the next raidwide, or 0: the cast on the boss's bar where there is one, else the hit.
    /// Lets a consumer tell raidwides apart (a familiar's Cover does not take Durga's Atomic Ray).
    /// </summary>
    public uint NextRaidwideActionId
    {
        get
        {
            if (!this.HasSolution)
                return 0u;
            var soonest = DateTime.MaxValue;
            var action = 0u;
            foreach (var (_, activation, t, a) in this.hints.PredictedDamage)
                if (t == AIHints.PredictedDamageType.Raidwide && activation < soonest)
                {
                    soonest = activation;
                    action = a;
                }
            return action;
        }
    }

    /// <summary>Seconds until the next tankbuster, or NaN.</summary>
    public float SecondsUntilTankbuster => this.SecondsUntilDamage(AIHints.PredictedDamageType.Tankbuster);

    /// <summary>Seconds until the next shared/stack damage, or NaN.</summary>
    public float SecondsUntilSharedDamage => this.SecondsUntilDamage(AIHints.PredictedDamageType.Shared);

    /// <summary>
    /// Party-slot bitmask of who the next tankbuster is aimed at, or 0. The local player is not reliably slot 0.
    /// </summary>
    public uint NextTankbusterTargets
    {
        get
        {
            if (!this.HasSolution)
                return 0u;
            var soonest = DateTime.MaxValue;
            BitMask mask = default;
            foreach (var (players, activation, t, _) in this.hints.PredictedDamage)
                if (t == AIHints.PredictedDamageType.Tankbuster && activation < soonest)
                {
                    soonest = activation;
                    mask = players;
                }
            return (uint)mask.Raw;
        }
    }

    /// <summary>
    /// Seconds until a hit the local player survives only with an invulnerability, or NaN. A hit of several times a
    /// tank's health kills before health is ever low (the Final Verse (Quantum)'s Spinelash).
    /// </summary>
    public float SecondsUntilInvulnerability => this.SecondsUntilDamageOnMe(AIHints.PredictedDamageType.Invulnerability);

    /// <summary>The fight in progress calls the tank's long cooldowns itself (<see cref="AIHints.TankCooldownsOnCall"/>).</summary>
    public bool TankCooldownsOnCall => this.HasSolution && this.hints.TankCooldownsOnCall;

    /// <summary>Seconds until a tankbuster aimed at the local player, or NaN when none is or it is aimed at someone else.</summary>
    public float SecondsUntilTankbusterOnMe => this.SecondsUntilDamageOnMe(AIHints.PredictedDamageType.Tankbuster);

    private float SecondsUntilDamageOnMe(AIHints.PredictedDamageType type)
    {
        if (!this.HasSolution)
            return float.NaN;
        var pc = this.world.Party.Player();
        var slot = pc != null ? this.world.Party.FindSlot(pc.InstanceID) : -1;
        if (slot < 0)
            return float.NaN;
        var soonest = DateTime.MaxValue;
        foreach (var (players, activation, t, _) in this.hints.PredictedDamage)
            if (t == type && players[slot] && activation < soonest)
                soonest = activation;
        return soonest == DateTime.MaxValue ? float.NaN : MathF.Max((float)(soonest - this.world.CurrentTime).TotalSeconds, 0f);
    }

    /// <summary>
    /// Is that world position clear of everything the module forbids now? <see cref="MaxCastTime"/> says how long
    /// a spot stays good.
    /// </summary>
    public bool IsPositionSafe(System.Numerics.Vector3 to)
        => !this.HasSolution || this.hints.IsPositionSafe(new WPos(to.X, to.Z));

    /// <summary>As <see cref="IsPositionSafe"/>, and the straight line there does not leave the arena.</summary>
    public bool IsDashSafe(System.Numerics.Vector3 from, System.Numerics.Vector3 to)
        => !this.HasSolution || this.hints.IsDashSafe(new WPos(from.X, from.Z), new WPos(to.X, to.Z));

    /// <summary>Seconds from now, floored at zero; NaN when nothing is coming.</summary>
    private static float Countdown(DateTime? at, DateTime now)
        => at is { } t ? MathF.Max((float)(t - now).TotalSeconds, 0f) : float.NaN;

    /// <summary>
    /// What to keep uptime on: the fight's forced target (Tiny Terror's arcane sphere), then the module's boss, else
    /// the player's own target. A dead forced target is ignored.
    /// </summary>
    private Actor? UptimeTarget(ModuleBase? module, Actor pc)
    {
        // The choice lives in Core (UptimeTargeting); only the floor raycast stays here. Before its fight starts a
        // loaded module is trash: follow what is fighting us, and the boss only with nothing engaged.
        var pulled = InCharge(module, pc);
        var target = UptimeTargeting.Choose(
            this.hints,
            this.world.Actors.Find(pc.TargetID),
            pulled ? module!.PrimaryActor : null,
            pulled,
            this.config.UptimeFollowsOwnTarget,
            () => this.PrioritisedTarget(pc),
            own => this.ReachableOnThisFloor(pc, own),
            () => this.EngagedTarget(pc)
                ?? (!pulled && module is { OpenField: false, PrimaryActor: { IsDeadOrDestroyed: false } boss } && !this.hints.IsForbiddenTarget(boss) ? boss : null));
        // A boss out in the open that nobody has pulled is not walked up to: walking into it starts it.
        if (module is { OpenField: true, Pulled: false } && target == module.PrimaryActor)
            return null;
        return target != null && this.encounterGround?.Contains(target.Position) != true && this.InTheFight(module, pc, target) ? target : null;
    }

    /// <summary>
    /// The enemy the module's priorities say to be on: among the highest-priority legal ones, the player's own target,
    /// else the nearest. Null when nothing is raised above the default.
    /// </summary>
    private Actor? PrioritisedTarget(Actor pc)
    {
        var best = this.hints.BestPrioritisedTarget(pc.Position, pc.TargetID, this.lastPrioritised);
        this.lastPrioritised = best?.InstanceID ?? 0ul;
        return best;
    }

    /// <summary>
    /// Whether the edge of <paramref name="target"/>'s hitbox can be walked to on the player's floor. The edge, because
    /// a huge boss's centre often hangs over the void (Shinryu is R22). Rejects a target on another floor or platform.
    /// </summary>
    private bool ReachableOnThisFloor(Actor pc, Actor target)
    {
        // same trust the dodge's own floor probe gets: where collision misreads the zone, don't let it veto
        if (this.floorProbeDistrusted || GameData.IsDeepDungeon(this.world.CurrentCFCID))
            return true;
        if (UptimeTargeting.HitboxEdge(pc.Position, target) is not { } edge)
            return true;
        var from = new Vector3(pc.PosRot.X, pc.PosRot.Y, pc.PosRot.Z);
        return GameData.PathHasFloor(from, new Vector3(edge.X, pc.PosRot.Y, edge.Z));
    }

    private readonly TargetSettle targetSettle = new();

    /// <summary>The configured band for a role. A boss-fight band never asks for more distance than the party is keeping.</summary>
    private RangeBand BandFor(Actor pc, Role role, Actor target, bool bossFight)
    {
        if (role is Role.Tank or Role.Melee)
            return new RangeBand(0f, this.config.MeleeBandPreferred, this.config.MeleeBandMax);
        if (!bossFight)
            return RangeBand.TrashReach;   // reach only: following the group here would walk a caster into the pack

        // A role-play kit can make a character ranged whatever its job; it plays as a caster.
        var category = role == pc.Role ? pc.Class.GetClassCategory() : ClassCategory.Caster;
        var band = BacklineBand.For(category, bossFight,
            new RangeBand(this.config.HealerBandMin, this.config.HealerBandPreferred, this.config.HealerBandMax),
            new RangeBand(this.config.CasterBandMin, this.config.CasterBandPreferred, this.config.CasterBandMax),
            new RangeBand(this.config.PhysRangedBandMin, this.config.PhysRangedBandPreferred, this.config.PhysRangedBandMax));
        return band.FollowGroup(RangeBand.GroupDistance(this.GroupPositions(pc), target.Position, target.HitboxRadius));
    }

    /// <summary>Other players in the party, living or dead. The alliance and NPC party members are not counted.</summary>
    private int OtherPlayers(Actor pc)
    {
        var n = 0;
        foreach (var member in this.world.Party.WithoutSlot(includeDead: true, excludeAlliance: true, excludeNPCs: true))
            if (member.InstanceID != pc.InstanceID && member.Type == ActorType.Player)
                ++n;
        return n;
    }

    /// <summary>NPC party members (Trust and Duty Support). They are a group for the band, but they do not pull.</summary>
    private int NpcPartyMembers()
    {
        var n = 0;
        foreach (var actor in this.world.Actors)
            if (actor.Type == ActorType.Buddy)
                ++n;
        return n;
    }

    /// <summary>Where the rest of the party stands: living players of this party only, no alliance and no NPCs.</summary>
    private List<WPos> GroupPositions(Actor pc)
    {
        var positions = new List<WPos>();
        foreach (var member in this.world.Party.WithoutSlot(includeDead: false, excludeAlliance: true, excludeNPCs: true))
            if (member.InstanceID != pc.InstanceID && member.Type == ActorType.Player)
                positions.Add(member.Position);
        return positions;
    }

    /// <summary>The enemy this picked last frame, so a tie between two mobs standing together stays where it was.</summary>
    private ulong lastPrioritised;

    /// <summary>What to walk to in trash when nothing is targeted: the nearest thing already in the fight.</summary>
    private Actor? EngagedTarget(Actor pc)
    {
        var best = this.hints.BestEngagedTarget(pc.Position, pc.TargetID, this.lastEngaged);
        this.lastEngaged = best?.InstanceID ?? 0ul;
        return best;
    }

    private ulong lastEngaged;

    /// <summary>
    /// How far the dodge walks to regain uptime with no authored arena. A nearby FATE puts its boss in the actor
    /// table long before it is on screen.
    /// </summary>
    private const float UptimeLeash = TrashHorizon;

    /// <summary>
    /// Uptime is regained only when the character is already in the fight: inside an authored arena, or within the
    /// leash of the target where there is none. The danger dodge is untouched.
    /// </summary>
    private static bool InCharge(ModuleBase? module, Actor pc) => module != null && module.InCharge(pc.Position);

    private bool InTheFight(ModuleBase? module, Actor pc, Actor target)
    {
        // the arena is the leash for the boss's fight, or for walking to its boss; trash before it keeps the plain one
        if (module != null && module is not OpenWorldFate && (module.Pulled || target == module.PrimaryActor))
            return module.Bounds.Contains(module.Center, pc.Position);

        // A pulled boss out in the open that this character was already in reach of is followed further: it moves.
        var openBoss = module is OpenWorldFate { Pulled: true } && target == module.PrimaryActor;
        var leash = UptimeTargeting.LeashFor(UptimeLeash, openBoss && target.InstanceID == this.followedOpenBoss);
        var inside = (target.Position - pc.Position).LengthSq() <= leash * leash;
        if (openBoss)
            this.followedOpenBoss = inside ? target.InstanceID : 0ul;
        return inside;
    }

    /// <summary>The pulled open-field boss this character was last in the leash of, 0 for none.</summary>
    private ulong followedOpenBoss;

    /// <summary>Every place an actor stands is, by definition, ground. Cheapest possible arena survey.</summary>
    private void ObserveFootprint(Actor pc)
    {
        this.footprint.EnterZone(this.world.CurrentZone);
        if (this.voidsZone != this.world.CurrentZone)
        {
            this.voidsZone = this.world.CurrentZone;
            this.knownVoids.Clear(); // a hole in the last arena says nothing about this one
            this.stuckDodge.Clear();
            this.floorProbeStoodDown = false; // re-evaluate the probe in the new zone
            this.floorProbeDistrusted = false;
            this.probeRejectStreak = 0;
            this.knownGround.Reset();
        }

        var playerY = pc.PosRot.Y;
        foreach (var a in this.world.Actors)
        {
            if (a.IsDeadOrDestroyed || a.Type is not (ActorType.Player or ActorType.Enemy or ActorType.Buddy))
                continue;
            this.footprint.Observe(a.Position, a.PosRot.Y - playerY);
            if (MathF.Abs(a.PosRot.Y - playerY) <= ArenaFootprint.SameFloorTolerance)
            {
                this.knownGround.Observe(a.Position);
                // somebody standing in a "hole" settles it: the probe was wrong there
                for (var i = this.knownVoids.Count - 1; i >= 0; --i)
                    if ((this.knownVoids[i] - a.Position).LengthSq() < VoidRadius * VoidRadius)
                        this.knownVoids.RemoveAt(i);
            }
        }
        // last, so ground that started over partway through the loop still has the character's own cell this frame
        this.knownGround.Observe(pc.Position);
    }

    /// <summary>How many times a frame we will ask the floor and re-solve before giving up and holding.</summary>
    private const int MaxFloorRetries = 3;

    /// <summary>Remembered holes are marked this wide, so the re-solve steps past rather than one cell over.</summary>
    private const float VoidRadius = 2f;

    /// <summary>Zones do not sprout new holes mid-fight; this is only a cap on unbounded growth.</summary>
    private const int MaxRememberedVoids = 64;

    /// <summary>
    /// Refuse a destination the character would fall from. The observed footprint is a rectangle, which calls a donut
    /// arena's hole solid; the floor probe catches that. A hole found is kept as an obstacle for the rest of the zone.
    /// </summary>
    private SafeSpot RejectFloorless(Actor pc, SafeSpot spot, DateTime now, float margin, UptimeGoal? goal, float horizon)
    {
        if (!spot.NeedToMove || !spot.Found)
            return spot;

        // Deep dungeons have walls, not ledges, and the probe can read a flat floor as no floor every frame (Orthos 21-30).
        if (this.floorProbeDistrusted || GameSync.GameData.IsDeepDungeon(this.world.CurrentCFCID))
            return spot;

        var from = pc.PosRot;

        // Check the probe against the one spot known to be standable, the one being stood on. If it disagrees it is
        // wrong here and every cell would read as a hole: stand down rather than freeze.
        if (!GameSync.GameData.HasFloorAt(from.X, from.Z, from.Y))
        {
            // only log the transition, so a live pull can tell "stood down" from "never ran"
            if (!this.floorProbeStoodDown)
            {
                Service.Log.Information("Minerva floor probe: STOOD DOWN — no floor detected under the player's own feet (miscalibrated ray or unloaded collision); floor checks disabled until it reads floor again.");
                this.floorProbeStoodDown = true;
            }
            return spot;
        }
        if (this.floorProbeStoodDown)
        {
            Service.Log.Information("Minerva floor probe: RECOVERED — floor detected under the player's feet; floor checks re-enabled.");
            this.floorProbeStoodDown = false;
        }

        for (var attempt = 0; attempt < MaxFloorRetries; ++attempt)
        {
            if (RouteHasFloor(from, spot))
                return spot;

            Service.Log.Information($"Minerva floor probe: REJECTED dodge target {spot.Target} — no floor along the path (attempt {attempt + 1}/{MaxFloorRetries}); re-solving around the void.");

            // A probe that refuses frame after frame is misreading the zone (Orthos), and every hole it remembered is
            // fake: stand down for the zone and forget them.
            this.probeRejectStreak = (now - this.probeLastReject).TotalSeconds <= 0.25 ? this.probeRejectStreak + 1 : 1;
            this.probeLastReject = now;
            if (this.probeRejectStreak >= 30)
            {
                Service.Log.Information($"Minerva floor probe: STOOD DOWN — {this.probeRejectStreak} refusals in a row on ground nobody fell from; misreading this zone, floor checks off until the next one.");
                this.floorProbeDistrusted = true;
                this.knownVoids.Clear();
                return spot;
            }
            this.RememberVoid(spot.Target);
            this.hints.TemporaryObstacles.Add(new SDCircle(spot.Target, VoidRadius));
            spot = ArenaPathfinder.Solve(this.hints, now, horizonSeconds: horizon, safetyMargin: margin, goal: goal,
                clearanceLead: Math.Clamp(this.config.AutoDodgeClearanceLead, 0f, 5f));
            if (!spot.NeedToMove || !spot.Found)
                return spot;
        }

        // three answers in a row over the void: holding beats walking off, even inside an AOE
        Service.Log.Information("Minerva floor probe: HELD — three floorless answers in a row; holding position rather than dodging off the edge.");
        return SafeSpot.Stay;
    }

    /// <summary>
    /// Is there floor along every leg the character will walk? Not the straight line: a path bending round an AOE can
    /// cross a ledge the chord never touches. Falls back to the chord when there is no route.
    /// </summary>
    private bool RouteHasFloor(Vector4 from, SafeSpot spot)
    {
        var at = new Vector3(from.X, from.Y, from.Z);
        if (spot.Route is not { Count: > 0 } route)
            return this.SegmentHasFloor(at, new Vector3(spot.Target.X, from.Y, spot.Target.Z));

        for (var i = 0; i < route.Count; ++i)
        {
            var next = new Vector3(route[i].X, from.Y, route[i].Z);
            if (!this.SegmentHasFloor(at, next))
                return false;
            at = next;
        }
        return true;
    }

    /// <summary>One leg of the walk, sampled every four yalms. Ground somebody has stood on is ground whatever the ray says.</summary>
    private bool SegmentHasFloor(Vector3 from, Vector3 to)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var dist = MathF.Sqrt((dx * dx) + (dz * dz));
        var steps = Math.Clamp((int)MathF.Ceiling(dist / 4f), 1, 8);
        for (var i = 1; i <= steps; ++i)
        {
            var t = (float)i / steps;
            var x = from.X + (dx * t);
            var z = from.Z + (dz * t);
            if (this.knownGround.Contains(new WPos(x, z)))
                continue;
            if (!GameSync.GameData.HasFloorAt(x, z, from.Y))
                return false;
        }
        return true;
    }

    private void RememberVoid(WPos p)
    {
        for (var i = 0; i < this.knownVoids.Count; ++i)
            if ((this.knownVoids[i] - p).LengthSq() < VoidRadius * VoidRadius)
                return;
        if (this.knownVoids.Count < MaxRememberedVoids)
            this.knownVoids.Add(p);
    }

    /// <summary>Re-apply the holes learned so far. Cleared with the footprint on a zone change.</summary>
    private void ApplyKnownVoids()
    {
        for (var i = 0; i < this.knownVoids.Count; ++i)
            this.hints.TemporaryObstacles.Add(new SDCircle(this.knownVoids[i], VoidRadius));
    }

    /// <summary>How long an unchanged answer may be reused before it is worked out again.</summary>
    private const double ResolveInterval = 0.08d;

    /// <summary>How far the character may drift from where a solve was made before it is redone.</summary>
    private const float ResolveDrift = 1.5f;

    /// <summary>
    /// The pathfinder's answer, solved afresh only when a zone appears, resolves or changes hands, the character
    /// drifts, the chosen spot stops being safe, or the deadline passes. Solving is the costliest thing done per frame.
    /// </summary>
    private SafeSpot SolveOrReuse(Actor pc, DateTime now, float horizon, float margin, UptimeGoal? goal, float moveSpeed, float lead)
    {
        var zones = ZoneSignature(this.hints, now);
        var reuse = this.haveLastSolve
            && zones == this.lastSolveZones
            && (now - this.lastSolveAt).TotalSeconds < ResolveInterval
            && (pc.Position - this.lastSolvePlayer).LengthSq() < ResolveDrift * ResolveDrift
            && !(this.lastSolve.Found && this.hints.InImminentDanger(this.lastSolve.Target, now.AddSeconds(horizon + lead), margin));

        if (!reuse)
        {
            this.lastSolve = ArenaPathfinder.Solve(this.hints, now, horizonSeconds: horizon, safetyMargin: margin, goal: goal, moveSpeed: moveSpeed, clearanceLead: lead);
            this.lastSolveAt = now;
            this.lastSolveZones = zones;
            this.lastSolvePlayer = pc.Position;
            this.haveLastSolve = true;
        }

        return this.lastSolve;
    }

    /// <summary>
    /// A cheap stand-in for "the danger has not changed": zone count, owner and time left in quarter-second buckets.
    /// Shapes are rebuilt every frame and are not read. Time left rather than the activation, because many
    /// components stamp the activation from the clock every frame.
    /// </summary>
    private static ulong ZoneSignature(AIHints hints, DateTime now)
    {
        var s = 1469598103934665603ul ^ (ulong)hints.ForbiddenZones.Count;
        for (var i = 0; i < hints.ForbiddenZones.Count; ++i)
        {
            var z = hints.ForbiddenZones[i];
            var left = Math.Clamp((z.Activation - now).TotalSeconds, -1d, 60d);
            s = (s ^ (ulong)(long)(left * 4d + 8d)) * 1099511628211ul;
            s = (s ^ z.Source) * 1099511628211ul;
        }
        return s;
    }

    /// <summary>How far a keep-moving step goes: far enough to count as walking, short enough to stay on safe floor.</summary>
    private const float PacingStep = 4f;

    /// <summary>Where the last pacing step was sent, so the next one goes somewhere else.</summary>
    private WPos pacingTarget;

    /// <summary>
    /// Walk on the spot when the mechanic punishes standing still. Only when the solve has nothing to do: real danger
    /// still decides where to go.
    /// </summary>
    private SafeSpot KeepMoving(Actor pc, DateTime now, float margin, float lookahead)
    {
        if (!this.hints.MustKeepMoving(now) || this.Current.NeedToMove)
            return this.Current;

        var deadline = now.AddSeconds(lookahead);
        var arrived = this.pacingTarget != default && (pc.Position - this.pacingTarget).LengthSq() < 1f;
        if (this.pacingTarget != default && !arrived && this.Walkable(this.pacingTarget, deadline, margin))
            return new SafeSpot { NeedToMove = true, Found = true, Target = this.pacingTarget };

        // Eight headings, furthest from the last step first, so the character travels rather than shuffling in place.
        var best = default(WPos);
        var bestScore = float.MinValue;
        for (var i = 0; i < 8; ++i)
        {
            var candidate = pc.Position + (new Angle(i * (Angle.TwoPI / 8f)).ToDirection() * PacingStep);
            if (!this.Walkable(candidate, deadline, margin))
                continue;
            var score = this.pacingTarget == default ? 1f : (candidate - this.pacingTarget).Length();
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (bestScore == float.MinValue)
            return this.Current;   // boxed in: standing still is bad, walking into an AOE is worse

        this.pacingTarget = best;
        return new SafeSpot { NeedToMove = true, Found = true, Target = best };
    }

    private bool Walkable(WPos p, DateTime deadline, float margin)
        => this.hints.Bounds.Contains(this.hints.Center, p) && !this.hints.InImminentDanger(p, deadline, margin);

    private void ResolveFacing(Actor pc, DateTime deadline)
    {
        this.gazeTurnNow = pc.Rotation;

        if (this.hints.ForbiddenDirections.Count == 0)
        {
            this.EndGazeTurn();
            return;
        }

        this.FacingConstrained = true;

        if (!this.hints.TryFindBestFacing(deadline, pc.Rotation, out var facing, out var gazesHit))
            return;

        // No fully safe heading is normal late in a fight (Eye to Eye's orbs cover every heading): turn to the least bad.
        this.FacingImpossible = gazesHit > 0;

        // already clear: the preferred facing comes back untouched
        if (facing.AlmostEqual(pc.Rotation, 0.01f))
        {
            this.EndGazeTurn();
            return;
        }

        this.SafeFacing = facing;
        if (!this.config.AutoFaceGazes)
            return;

        // Once per episode, not once per frame.
        if (!this.turningForGaze)
        {
            this.turningForGaze = true;
            this.gazeFaceIssues = 0;
            this.gazeTurnStarted = this.world.CurrentTime;
            this.gazeTurnFrom = pc.Rotation;
            Service.Log.Information($"Minerva gaze: turning away from {this.hints.ForbiddenDirections.Count} arc(s) to {facing.Deg:0} degrees ({(gazesHit > 0 ? $"no clear heading, {gazesHit} still on us" : "clear heading")}).");
        }

        // Every frame: an auto-attack swing re-faces the character at its target (Eye to Eye), and so does the
        // rotation on every action.
        GameData.StopAutoAttack();
        ++this.gazeFaceIssues;
        this.movement.Face(facing);
    }

    /// <summary>Close a turn episode and log it: a heading re-issued hundreds of times was being fought by the rotation.</summary>
    private void EndGazeTurn()
    {
        if (!this.turningForGaze)
            return;
        this.turningForGaze = false;
        var held = (this.world.CurrentTime - this.gazeTurnStarted).TotalSeconds;
        var turned = Math.Abs((this.gazeTurnNow - this.gazeTurnFrom).Normalized().Deg);
        Service.Log.Information($"Minerva gaze: facing released after {held:0.0}s; the heading was re-issued {this.gazeFaceIssues} time(s) and the character turned {turned:0} degree(s).");
    }

    /// <summary>
    /// Ask for a specific side for the next few seconds. Expires on its own, so a rotation that stops cannot pin the
    /// character behind a boss; the caller re-asserts while it still wants it.
    /// </summary>
    public void RequestPositional(Positional sides, double seconds)
    {
        this.requestedPositional = sides;
        this.requestedUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));
    }

    /// <summary>
    /// Stand still for the next few seconds though there is uptime to regain. Only uptime movement yields; danger
    /// still moves the character. Expires on its own; a later call replaces the deadline.
    /// </summary>
    public void RequestHold(double seconds)
        => this.holdUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));

    /// <summary>
    /// Stand within <paramref name="range"/> yalms of a point for the next few seconds, in place of uptime. Danger
    /// still wins. Expires on its own; 0 seconds releases it.
    /// </summary>
    public void RequestStandNear(WPos point, float range, double seconds)
    {
        this.standNearPoint = point;
        this.standNearRange = Math.Clamp(range, 1f, 30f);
        this.standNearUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));
    }

    public bool HoldActive => this.holdUntil > this.world.CurrentTime;

    /// <summary>The side set in force right now: a live rotation request, else the configured preference.</summary>
    private Positional ActivePositional
        => this.requestedUntil > this.world.CurrentTime ? this.requestedPositional : this.config.DesiredPositional;

    /// <summary>Ground that fires within this many seconds is being left: no cast budget is offered on it.</summary>
    private const float DoomedGroundSeconds = 30f;

    /// <summary>How close counts as having arrived, in yards. Below the solver's one-yard cell.</summary>
    private const float ArrivedRange = 0.5f;

    /// <summary>
    /// How long a chosen destination is kept before a changed picture may replace it, so a solve flipping between two
    /// answers cannot shuffle the character. Lethal ground underfoot overrides it.
    /// </summary>
    private const float MinCommitSeconds = 0.5f;

    /// <summary>
    /// Keep walking to the spot already chosen while it is safe and not reached. The solver is stateless, so its
    /// nearest safe cell flips between neighbours as the player moves and the dodge would stutter in place.
    /// </summary>
    private SafeSpot HoldCommitment(Actor pc, DateTime now, DateTime deadline, float margin, float moveSpeed, UptimeGoal? goal)
    {
        if (!this.Current.NeedToMove || !this.Current.Found)
        {
            this.committedTarget = null;
            this.committedRoute = null;
            return this.Current;
        }

        // A walk back to uptime is kept only while it still leads there (UptimeGoal.Supersedes), and only when nothing
        // threatens the character: during a dodge, trading for better uptime would reopen the shuffle.
        var outdated = this.committedTarget is { } was && goal is { } g && g.Supersedes(this.Current.Target, was)
            && !this.hints.InImminentDanger(pc.Position, deadline, margin);

        if (this.committedTarget is { } prev && (prev - pc.Position).Length() > ArrivedRange && !outdated)
        {
            // Keep going along the planned route, not the straight line, which crosses what the route bends round (a
            // Liquid Hell pool). The same route is handed on unchanged, so the follower keeps walking it.
            var ahead = this.committedRoute is { Count: > 0 } route ? ArenaPathfinder.RouteAhead(this.committedFrom, route, pc.Position) : null;
            // and still on the floor from where the character now is, which a knockback can change (RouteStaysOnFloor)
            var onFloor = ArenaPathfinder.RouteStaysOnFloor(this.hints, pc.Position, ahead is { Count: > 0 } ? ahead : [prev]);
            var clear = ahead is { Count: > 0 }
                ? ArenaPathfinder.RouteIsClear(this.hints, pc.Position, ahead, now, margin, moveSpeed)
                : this.WayStillClear(pc.Position, prev, now, margin, moveSpeed);
            if (!this.hints.InImminentDanger(prev, deadline, margin) && !this.hints.Misplaced(prev) && clear && onFloor
                && !ArenaPathfinder.PushedIntoDanger(this.hints, pc.Position, this.committedFrom, this.committedRoute is { Count: > 0 } kept ? kept : [prev],
                    this.Current.Route is { Count: > 0 } fresh ? fresh : [this.Current.Target], now, deadline, margin, moveSpeed))
                return this.Held(pc, prev, ahead);

            // Something changed, but a fresh answer every frame is a shuffle on the spot (Familiar Tactics): hold a
            // moment longer unless the ground underfoot is about to kill.
            if (onFloor && this.world.CurrentTime - this.committedAt < TimeSpan.FromSeconds(MinCommitSeconds)
                && !this.hints.InImminentDanger(pc.Position, deadline, margin)
                && !this.hints.InImminentDanger(prev, deadline, margin) && !this.hints.Misplaced(prev))
                return this.Held(pc, prev, ahead);
        }

        this.committedTarget = this.Current.Target;
        this.committedRoute = this.Current.Route;
        this.committedFrom = pc.Position;
        this.committedAt = this.world.CurrentTime;
        return this.Current;
    }

    /// <summary>The held destination, steered at the next corner of the committed route. Only the corners still ahead are
    /// handed on: a re-issue of the whole route would walk back to corners already passed.</summary>
    private SafeSpot Held(Actor pc, WPos target, List<WPos>? ahead)
    {
        if (ahead is not { Count: > 0 } || this.committedRoute == null)
            return this.Current with { Target = target, Direction = (target - pc.Position).Normalized() };
        var steer = ahead[^1];
        foreach (var corner in ahead)
        {
            if ((corner - pc.Position).Length() > ArrivedRange)
            {
                steer = corner;
                break;
            }
        }
        return this.Current with { Target = target, Direction = (steer - pc.Position).Normalized(), Waypoint = steer, Route = ahead };
    }

    /// <summary>
    /// Is the walk to a committed destination still clear, given when each part of it fires? A zone can appear across
    /// the path while the endpoint stays safe (Ahead of the Competition).
    /// </summary>
    private bool WayStillClear(WPos from, WPos to, DateTime now, float margin, float moveSpeed)
        => this.hints.WalkIsClear(from, to, now, margin, moveSpeed);

    /// <summary>
    /// Hints for content with no module, from enemy cast bars. With no arena, the dodge solves inside a circle
    /// around the player.
    /// </summary>
    private bool BuildTrashHints(Actor pc)
    {
        // Built every frame, telegraph or not: the arena, enemy list and uptime goal are still needed. A quest battle
        // script needs them even with guessing off.
        var quest = this.config.PlaySoloDuties && this.modules.ActiveZoneModule is QuestBattle.QuestBattle;
        var guess = this.config.AutoHintsForTrash ? this.autoHints : null;
        if (guess == null && !quest)
            return false;

        this.hints.Clear();
        this.hints.PlayerPosition = pc.Position;

        // Prefer the arena people have been seen standing in: a window centred on a player at a platform's edge has
        // half of itself over the drop.
        if (this.footprint.TryEstimate(pc.Position, out var center, out var bounds))
        {
            this.hints.Center = center;
            this.hints.Bounds = bounds;
        }
        else
        {
            this.hints.Center = pc.Position;
            this.hints.Bounds = new ArenaBoundsCircle(TrashHorizon);
        }

        // The only ground known is ground somebody has stood on; without it the guess steers into walls and ledges.
        // Not in a solo duty: the known ground is the character's own trail, and every mob off it reads as behind a
        // wall (The Oracle of Light). The floor probe still refuses a ledge.
        this.hints.WalkableGround = GameData.IsSoloDuty(this.world.CurrentCFCID) ? null : this.knownGround;
        // Footprints alone bend every walk in open country along where the party has been; there the navmesh's ground counts too.
        if (this.hints.WalkableGround != null)
            this.hints.WalkableMesh = this.meshGround.For(this.world.CurrentZone, this.world.CurrentCFCID, pc.InCombat, pc.PosRot.XYZ());

        // Enemies out of combat, or fighting someone outside the party, come in as undesirable, so this never reads
        // as "go and pull that".
        this.hints.SeedPotentialTargets(this.world.Actors, id => this.world.Party.FindSlot(id) >= 0);

        if (guess != null && (guess.Count != 0 || guess.GazeCount != 0))
        {
            guess.AddForbiddenZones(this.hints, this.modules.ActiveZoneModule is { } zone ? zone.ReplacesGuess : null);
            guess.AddForbiddenDirections(this.hints, pc.Position);
        }

        this.ApplyKnownVoids();
        this.stuckDodge.Apply(this.hints, this.world.CurrentTime);
        this.ApplyEncounterGround(pc);
        return true;
    }

    /// <summary>
    /// A critical encounter's ground the dodge and the walk may not use: its floor when shut out of one that is running,
    /// everything outside its circle when waiting in one open to join.
    /// </summary>
    private void ApplyEncounterGround(Actor pc)
    {
        if (this.modules.ActiveModule is { } module && module.ShutOut(pc.Position))
        {
            this.encounterGround = CriticalEncounterGround.KeepOut(module);
        }
        else if (this.world.CurrentCFCID is 1018 or 1093) // Occult Crescent's two zones: the only join circles known
        {
            GameData.CriticalEncountersOpenToJoin(this.openEncounters);
            if (this.openEncounters.Count == 0)
                this.announcedEncounters.Clear();
            foreach (var open in this.openEncounters)
            {
                var circle = CriticalEncounterGround.JoinCircle(open.Id, open.MarkerCenter);
                if (this.announcedEncounters.Add(open.Id))
                {
                    // beside BOCCHI's [CriticalEncounterGeometry] line, this is what adds an encounter to the table
                    Service.Log.Information($"Minerva: critical encounter '{open.Name}' ({open.Id}) is open to join. Join circle: "
                        + (circle is { } c ? $"({c.Center.X:0.#},{c.Center.Z:0.#}) r={c.Radius:0.#}y, {(CriticalEncounterGround.IsKnown(open.Id) ? "known" : "not known: the smallest, round its map marker")}" : "unknown")
                        + $"; map marker ({open.MarkerCenter.X:0.#},{open.MarkerCenter.Z:0.#}) r={open.MarkerRadius:0.#}.");
                }
                if (circle is { } join && CriticalEncounterGround.KeepIn(join.Center, join.Radius, pc.Position) is { } keepIn)
                {
                    this.encounterGround = keepIn;
                    break;
                }
            }
        }

        if (this.encounterGround != null)
            this.hints.TemporaryObstacles.Add(this.encounterGround);
    }
}
