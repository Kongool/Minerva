using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using Minerva;

namespace Minerva.Automation;

/// <summary>
/// Wrapper over a navmesh plugin's consumer IPC: Ariadne first, then vnavmesh, and the first that is ready drives.
/// A gate call throws when its plugin is not loaded, so presence is probed at most once a second and every drive
/// call is a no-op when absent.
/// </summary>
internal sealed class NavmeshIPC
{
    // calling a gate while the plugin is absent throws, and that must not be paid on every input sample
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);

    // One navmesh provider. The optional gates are Ariadne-only; where one is null the plain behaviour is used.
    private sealed class Backend(string name, Func<bool> ready,
        ICallGateSubscriber<List<Vector3>, bool, object> moveTo, ICallGateSubscriber<object> stop,
        ICallGateSubscriber<List<Vector3>, bool, float, object>? moveToWithTolerance = null,
        ICallGateSubscriber<int>? stallCount = null,
        ICallGateSubscriber<Vector3, object>? steerTo = null,
        ICallGateSubscriber<bool>? isSteering = null,
        ICallGateSubscriber<int>? numWaypoints = null,
        ICallGateSubscriber<float>? remainingDistance = null)
    {
        public string Name => name;
        public Func<bool> Ready => ready;
        public ICallGateSubscriber<List<Vector3>, bool, object> MoveTo => moveTo;
        public ICallGateSubscriber<object> Stop => stop;

        /// <summary>Per-path waypoint tolerance, leaving the global setting alone. Null when unsupported.</summary>
        public ICallGateSubscriber<List<Vector3>, bool, float, object>? MoveToWithTolerance => moveToWithTolerance;

        /// <summary>Stalls on the current path, reset on every Move/Stop. Null when unsupported.</summary>
        public ICallGateSubscriber<int>? StallCount => stallCount;

        /// <summary>Steer straight at a point through the backend's own input hook, re-issued per tick. Null when unsupported.</summary>
        public ICallGateSubscriber<Vector3, object>? SteerTo => steerTo;

        /// <summary>Is the follower steering (SteerTo) rather than walking waypoints? Null when unsupported.</summary>
        public ICallGateSubscriber<bool>? IsSteering => isSteering;

        /// <summary>Waypoints the follower still holds. Null when unsupported.</summary>
        public ICallGateSubscriber<int>? NumWaypoints => numWaypoints;

        /// <summary>Yalms left on the path the follower holds, -1 when idle. Null when unsupported.</summary>
        public ICallGateSubscriber<float>? RemainingDistance => remainingDistance;
    }

    private readonly Backend[] backends;
    private DateTime lastProbe;
    private Backend? active;   // last-resolved ready backend (cached between probes)
    private Backend? driving;  // backend we last issued a MoveTo to, so Stop targets the right one
    private bool everLogged;   // so the first resolution logs even when it resolves to "none"
    private string? loggedName; // last backend name we logged, to log only on change (no per-probe spam)
    private readonly Func<NavmeshChoice> choice; // which plugin auto-move is locked to
    private NavmeshChoice probedChoice;          // the choice the cached backend was resolved under

    public NavmeshIPC(Func<NavmeshChoice> choice)
    {
        this.choice = choice;
        var pi = Service.PluginInterface;

        var vnavReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");

        this.backends =
        [
            new Backend("Ariadne",
                // Presence, not mesh state: Path.MoveTo and Path.SteerTo follow points we supply and need no mesh, and
                // gating on one would stand down through a mesh build. The tag exists while the plugin is loaded.
                () => Service.PluginInterface.TryGetData<bool[]>("ariadne.NavReady", out _),
                pi.GetIpcSubscriber<List<Vector3>, bool, object>("Ariadne.Path.MoveTo"),
                pi.GetIpcSubscriber<object>("Ariadne.Path.Stop"),
                pi.GetIpcSubscriber<List<Vector3>, bool, float, object>("Ariadne.Path.MoveToWithTolerance"),
                pi.GetIpcSubscriber<int>("Ariadne.Path.StallCount"),
                pi.GetIpcSubscriber<Vector3, object>("Ariadne.Path.SteerTo"),
                pi.GetIpcSubscriber<bool>("Ariadne.Path.IsSteering"),
                pi.GetIpcSubscriber<int>("Ariadne.Path.NumWaypoints"),
                pi.GetIpcSubscriber<float>("Ariadne.Path.RemainingDistance")),
            new Backend("vnavmesh",
                () => vnavReady.InvokeFunc(),
                pi.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo"),
                pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop"),
                numWaypoints: pi.GetIpcSubscriber<int>("vnavmesh.Path.NumWaypoints")),
        ];
    }

    /// <summary>Whether a backend may be used under the configured choice: any under Auto, only the named one otherwise.</summary>
    internal static bool Allowed(string backend, NavmeshChoice choice) => choice switch
    {
        NavmeshChoice.Ariadne => backend == "Ariadne",
        NavmeshChoice.Vnavmesh => backend == "vnavmesh",
        _ => true,
    };

    /// <summary>True when some navmesh backend is ready to drive.</summary>
    public bool Ready() => this.Resolve() != null;

    /// <summary>Name of the active backend ("Ariadne" / "vnavmesh"), or null when none is ready.</summary>
    public string? ActiveName => this.active?.Name;

    // pick the first ready backend, cached and re-probed at most once per interval
    private Backend? Resolve()
    {
        var now = DateTime.UtcNow;
        var wanted = this.choice();
        if (now - this.lastProbe >= ProbeInterval || wanted != this.probedChoice)
        {
            this.lastProbe = now;
            this.probedChoice = wanted;
            this.active = null;
            foreach (var b in this.backends)
            {
                if (!Allowed(b.Name, wanted))
                    continue;
                try { if (b.Ready()) { this.active = b; break; } }
                catch { /* that plugin isn't loaded — try the next */ }
            }

            // log only when the resolved backend changes
            var name = this.active?.Name;
            if (!this.everLogged || name != this.loggedName)
            {
                this.everLogged = true;
                this.loggedName = name;
                Service.Log.Information(name != null
                    ? $"Minerva: navmesh backend ready -> {name} (auto-move will path through it)."
                    : "Minerva: no navmesh backend ready (auto-move steers directly).");
            }
        }
        return this.active;
    }

    /// <summary>
    /// Whether a navmesh path is being followed, by Ariadne or by vnavmesh. Read from their shared-data flags, so it
    /// is cheap enough to ask every frame.
    /// </summary>
    public bool PathRunning()
    {
        var pi = Service.PluginInterface;
        if (pi.TryGetData<bool[]>("ariadne.PathIsRunning", out var a) && a is { Length: > 0 } && a[0])
            return true;
        if (pi.TryGetData<bool[]>("vnav.PathIsRunning", out var v) && v is { Length: > 0 } && v[0])
            return true;
        return false;
    }

    /// <summary>Follow a straight one-waypoint path to <paramref name="dest"/> (walk). No-op if no backend is ready.</summary>
    public void MoveTo(Vector3 dest) => this.MoveTo([dest]);

    /// <summary>
    /// Walk <paramref name="path"/> in order. The backends do no pathfinding: a one-point path is a straight line.
    /// </summary>
    public void MoveTo(List<Vector3> path) => this.MoveTo(path, null);

    /// <summary>
    /// Walk <paramref name="path"/> in order, asking for <paramref name="tolerance"/> yards of waypoint-pass slack
    /// when the backend supports a per-path value.
    /// </summary>
    public void MoveTo(List<Vector3> path, float? tolerance)
    {
        var b = this.Resolve();
        if (b == null || path.Count == 0)
            return;
        try
        {
            if (tolerance is { } tol && b.MoveToWithTolerance != null)
                b.MoveToWithTolerance.InvokeAction(path, false, tol);
            else
                b.MoveTo.InvokeAction(path, false);
            this.driving = b;
        }
        catch { /* backend unloaded mid-flight — ignore */ }
    }

    /// <summary>Can the active backend steer directly, without a path? (Ariadne only.)</summary>
    public bool CanSteer => (this.driving ?? this.Resolve())?.SteerTo != null;

    /// <summary>
    /// Steer straight at <paramref name="dest"/> through the backend's own input hook. Re-issue every tick; the
    /// backend stops itself on arrival.
    /// </summary>
    public void Steer(Vector3 dest)
    {
        var b = this.Resolve();
        if (b?.SteerTo == null)
            return;
        try { b.SteerTo.InvokeAction(dest); this.driving = b; }
        catch { /* backend unloaded mid-flight — ignore */ }
    }

    /// <summary>
    /// Stalls the follower has seen on the path it is walking now, or 0 when the backend cannot say. A knockback or
    /// stun ticks it too, so one stall is not evidence the route is wrong.
    /// </summary>
    public int StallCount()
    {
        var b = this.driving ?? this.Resolve();
        if (b?.StallCount == null)
            return 0;
        try { return b.StallCount.InvokeFunc(); }
        catch { return 0; }
    }

    /// <summary>Is the follower steering at a point rather than walking waypoints? Null when the backend cannot say.</summary>
    public bool? IsSteering()
    {
        var b = this.driving ?? this.Resolve();
        if (b?.IsSteering == null)
            return null;
        try { return b.IsSteering.InvokeFunc(); }
        catch { return null; }
    }

    /// <summary>Waypoints the follower still holds, or null when the backend cannot say.</summary>
    public int? NumWaypoints()
    {
        var b = this.driving ?? this.Resolve();
        if (b?.NumWaypoints == null)
            return null;
        try { return b.NumWaypoints.InvokeFunc(); }
        catch { return null; }
    }

    /// <summary>Yalms left on the path the follower holds (-1 when idle), or null when the backend cannot say.</summary>
    public float? RemainingDistance()
    {
        var b = this.driving ?? this.Resolve();
        if (b?.RemainingDistance == null)
            return null;
        try { return b.RemainingDistance.InvokeFunc(); }
        catch { return null; }
    }

    /// <summary>Drop the path on whichever backend we last drove. No-op if none.</summary>
    public void Stop()
    {
        var b = this.driving ?? this.active;
        this.driving = null;
        if (b == null)
            return;
        try { b.Stop.InvokeAction(); }
        catch { /* absent — nothing to stop */ }
    }
}
