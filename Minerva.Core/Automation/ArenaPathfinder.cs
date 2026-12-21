namespace Minerva;

/// <summary>Which sides of a target are acceptable to stand on. A set: most melee are happy with rear or flank.</summary>
[Flags]
public enum Positional
{
    /// <summary>No preference — every side satisfies.</summary>
    Any = 0,
    Front = 1,
    Flank = 2,
    Rear = 4,
}

/// <summary>
/// How far from the target a role wants to stand: never closer than <see cref="Min"/>, never further than
/// <see cref="Max"/>, and when it has to move, to <see cref="Preferred"/>. All three from the target's hitbox edge.
/// </summary>
public readonly record struct RangeBand(float Min, float Preferred, float Max)
{
    /// <summary>How close to <see cref="Preferred"/> counts as arrived.</summary>
    public const float StopTolerance = 1f;

    /// <summary>The narrowest a band may be, so there is always somewhere inside it to stand.</summary>
    public const float MinWidth = 1f;

    /// <summary>Tanks and melee: on the hitbox, never more than three yalms off it.</summary>
    public static readonly RangeBand Melee = new(0f, 1.5f, 3f);

    /// <summary>Casters, ranged and healers: out of the cleaves, inside the stacks and heals.</summary>
    public static readonly RangeBand Ranged = new(8f, 12f, 15f);

    /// <summary>Healers in a boss fight: close, so the whole party stays inside the heals.</summary>
    public static readonly RangeBand Healer = new(1f, 8f, 12f);

    /// <summary>Casters in a boss fight: further out, so a dashing boss sweeps a narrower arc.</summary>
    public static readonly RangeBand Caster = new(5f, 12f, 18f);

    /// <summary>Physical ranged in a boss fight: no cast times, so the band only brings them in from out of reach.</summary>
    public static readonly RangeBand PhysRanged = new(1f, 12f, 20f);

    /// <summary>The backline out of a boss fight: no band, a walk in only when nothing it has can reach.</summary>
    public static readonly RangeBand TrashReach = new(0f, 20f, 23f);

    /// <summary>Tanks share the melee band; healers and unknown roles the ranged one.</summary>
    public static RangeBand DefaultFor(Role role) => role is Role.Tank or Role.Melee ? Melee : Ranged;

    /// <summary>
    /// This band made consistent: no negatives, at least a yalm wide, and <see cref="Preferred"/> a whole tolerance
    /// inside each edge where there is room, so a walk never arrives outside the band.
    /// </summary>
    public RangeBand Normalized()
    {
        var max = MathF.Max(this.Max, MinWidth);
        var min = Math.Clamp(this.Min, 0f, max - MinWidth);
        var low = min + StopTolerance;
        var high = max - StopTolerance;
        return new(min, low <= high ? Math.Clamp(this.Preferred, low, high) : (min + max) / 2f, max);
    }

    /// <summary>Where a walk to the band stops: within the tolerance of Preferred, and never outside the band.</summary>
    public (float Low, float High) StopWindow
        => (MathF.Max(this.Preferred - StopTolerance, this.Min), MathF.Min(this.Preferred + StopTolerance, this.Max));

    /// <summary>
    /// This band with its minimum and preferred distance capped at where the group stands, so a caster is never
    /// run away from a party stacked on the boss. The maximum is untouched.
    /// </summary>
    public RangeBand FollowGroup(float? groupDistance)
    {
        if (groupDistance is not { } g)
            return this;
        var min = MathF.Min(this.Min, g);
        return new(min, MathF.Min(this.Preferred, MathF.Max(g, min)), this.Max);
    }

    /// <summary>
    /// How far the rest of the group stands from the target's hitbox edge: the median, so one member running off
    /// drags nobody after it. Null with nobody else to go by.
    /// </summary>
    public static float? GroupDistance(IReadOnlyList<WPos> others, WPos target, float hitboxRadius)
    {
        if (others.Count == 0)
            return null;
        var d = new float[others.Count];
        for (var i = 0; i < d.Length; ++i)
            d[i] = MathF.Max((others[i] - target).Length() - hitboxRadius, 0f);
        Array.Sort(d);
        var mid = d.Length / 2;
        return d.Length % 2 == 1 ? d[mid] : (d[mid - 1] + d[mid]) / 2f;
    }
}

/// <summary>What the dodge aims for when nothing needs avoiding: within <see cref="Range"/> of the target, on the
/// requested side.</summary>
public readonly record struct UptimeGoal(WPos Target, Angle Rotation, float Range, Positional Positional = Positional.Any, float BoundaryMarginDeg = 15f, float MinRange = 0f)
{
    // the two lines that separate the three sides, measured off the target's facing
    private const float FrontFlankEdge = 45f;
    private const float FlankRearEdge = 135f;

    /// <summary>The ring the walk back aims for, as distances from the target's centre. Left at zero, it is the band.</summary>
    public float AimLow { get; init; }

    /// <inheritdoc cref="AimLow"/>
    public float AimHigh { get; init; }

    /// <summary>The ring a walk to the band should end in.</summary>
    public (float Low, float High) Aim => this.AimHigh > 0f ? (this.AimLow, this.AimHigh) : (this.MinRange, this.Range);

    /// <summary>
    /// The goal for keeping a player useful against a target; without a band, the role's default. A band starting
    /// at zero gets no floor: one at the hitbox edge would walk a melee out of a big hitbox.
    /// </summary>
    public static UptimeGoal For(Actor target, Role role, Positional positional = Positional.Any, float boundaryMarginDeg = 15f, RangeBand? band = null)
    {
        var b = (band ?? RangeBand.DefaultFor(role)).Normalized();
        var r = target.HitboxRadius;
        var (low, high) = b.StopWindow;
        return new(target.Position, target.Rotation, r + b.Max, positional, boundaryMarginDeg, b.Min > 0f ? r + b.Min : 0f)
        {
            AimLow = r + low,
            AimHigh = r + high,
        };
    }

    /// <summary>How far outside the useful band this point is, in yalms. Zero anywhere inside it.</summary>
    public float ExcessRange(WPos p)
    {
        var d = (p - this.Target).Length();
        if (d > this.Range)
            return d - this.Range;
        return d < this.MinRange ? this.MinRange - d : 0f;   // too close is out of position too, for a backline job
    }

    /// <summary>How much nearer the band a fresh destination must be to replace one being walked to: a cell, so two
    /// neighbouring cells cannot trade places every frame.</summary>
    private const float ReplanGain = 1f;

    /// <summary>
    /// Whether <paramref name="fresh"/> is more than a cell nearer the band than <paramref name="committed"/>: a
    /// destination kept only for being safe may lead nowhere (a boss that has since walked off).
    /// </summary>
    public bool Supersedes(WPos fresh, WPos committed) => this.ExcessRange(committed) > this.ExcessRange(fresh) + ReplanGain;

    /// <summary>
    /// How far this point sits, in degrees, from the best place to stand inside the required arc; null when no
    /// side is required. The best place is a margin inside the arc's border, not its centre, so the next side is a
    /// short turn away (a Monk has only an oGCD between flank and rear). Both mirror sides qualify.
    /// </summary>
    public float? DegreesFromPreferredStand(WPos p)
    {
        if (this.Positional == Positional.Any)
            return null;

        var off = p - this.Target;
        if (off.LengthSq() < 0.0001f)
            return null;

        var accepted = this.Positional; // copied out: a struct's local function cannot touch `this`
        var margin = MathF.Max(this.BoundaryMarginDeg, 0f);
        var rel = MathF.Abs((Angle.FromDirection(off) - this.Rotation).Normalized().Deg);
        float? best = null;

        // flank prefers its rear edge: flank and rear is the pairing melee use
        Consider(Positional.Front, FrontFlankEdge - margin);
        Consider(Positional.Flank, FlankRearEdge - margin);
        Consider(Positional.Rear, FlankRearEdge + margin);
        return best;

        void Consider(Positional side, float idealRel)
        {
            if ((accepted & side) == 0)
                return;
            var d = MathF.Abs(rel - idealRel);
            best = best is { } b ? MathF.Min(b, d) : d;
        }
    }

    /// <summary>
    /// Seconds of running half a switch across the border may cost. 0.8s for the round trip fits inside the
    /// shortest GCD with room for the animation lock.
    /// </summary>
    public const float SwitchBudgetSeconds = 0.4f;

    /// <summary>
    /// How far inside its border a side has to be before it counts as held. Set by distance, since fifteen degrees
    /// are a yalm and a half round a small mob and eight round a huge hitbox: the depth that costs
    /// <see cref="SwitchBudgetSeconds"/> of running, between a third of the margin and the margin.
    /// </summary>
    public float MinimumDepthDeg
    {
        get
        {
            var margin = MathF.Max(this.BoundaryMarginDeg, 0f);
            if (margin <= 0f || this.Range <= 0.01f)
                return margin;
            var budgetYalms = SwitchBudgetSeconds * ArenaPathfinder.DefaultMoveSpeed;
            var byDistance = (budgetYalms / this.Range).Radians().Deg;
            return Math.Clamp(byDistance, margin / 3f, margin);
        }
    }

    /// <summary>
    /// Is this point on a requested side and at least <see cref="MinimumDepthDeg"/> inside it? A cell a step past
    /// the border is lost when the boss turns a few degrees.
    /// </summary>
    public bool SatisfiedInside(WPos p)
    {
        if (this.Positional == Positional.Any)
            return true;
        var off = p - this.Target;
        if (off.LengthSq() < 0.0001f)
            return false;
        var rel = MathF.Abs((Angle.FromDirection(off) - this.Rotation).Normalized().Deg);
        var m = this.MinimumDepthDeg;
        if ((this.Positional & Positional.Front) != 0 && rel <= FrontFlankEdge - m)
            return true;
        if ((this.Positional & Positional.Flank) != 0 && rel >= FrontFlankEdge + m && rel <= FlankRearEdge - m)
            return true;
        if ((this.Positional & Positional.Rear) != 0 && rel >= FlankRearEdge + m)
            return true;
        return false;
    }

    /// <summary>Is this point on the requested side of the target?</summary>
    public bool Satisfied(WPos p)
    {
        if (this.Positional == Positional.Any)
            return true;

        var off = p - this.Target;
        if (off.LengthSq() < 0.0001f)
            return false; // standing exactly on it has no side

        var rel = MathF.Abs((Angle.FromDirection(off) - this.Rotation).Normalized().Deg);
        var side = rel switch
        {
            <= 45f => Positional.Front,
            >= 135f => Positional.Rear,
            _ => Positional.Flank,
        };

        return (this.Positional & side) != 0;
    }
}

/// <summary>Result of a dodge solve.</summary>
/// <param name="Target">Where the dodge ends up.</param>
/// <param name="Waypoint">Where to steer right now: a point short of <see cref="Target"/> when the route bends.</param>
/// <param name="Route">The whole path to <see cref="Target"/>. Null when no grid route was computed.</param>
public readonly record struct SafeSpot(bool NeedToMove, bool Found, WPos Target, WDir Direction, WPos Waypoint = default, IReadOnlyList<WPos>? Route = null)
{
    public static readonly SafeSpot Stay = new(false, true, default, default);

    /// <summary>The point to move toward, falling back to the destination when no route was computed.</summary>
    public WPos Steer => this.Waypoint == default ? this.Target : this.Waypoint;
}

/// <summary>
/// The auto-dodge solver: when the player is in, or about to be in, a danger zone, it rasterizes the arena into a
/// grid and returns the nearest cell clear of every imminent zone. Deterministic, and testable with no game.
/// </summary>
public static class ArenaPathfinder
{
    /// <summary>Unsprinted run speed, yalms per second — what reachability is judged against.</summary>
    public const float DefaultMoveSpeed = 6f;

    /// <summary>How far past the horizon a dodge's destination should preferably stay clear, in seconds: about one
    /// wave interval (Blot's columns are two seconds apart).</summary>
    private const float LookPastHorizon = 3f;

    public static SafeSpot Solve(AIHints hints, DateTime now, float horizonSeconds = 3f, float cellSize = 1f, float safetyMargin = 0f, UptimeGoal? goal = null, float moveSpeed = DefaultMoveSpeed, float clearanceLead = 0f)
    {
        // A solve asks the same grid question several times, so its grids are kept while it runs (see GridFor).
        if (hints.SolveGrids != null)
            return SolveOnce(hints, now, horizonSeconds, cellSize, safetyMargin, goal, moveSpeed, clearanceLead);   // a retry inside a solve
        hints.SolveGrids = [];
        try
        {
            return SolveOnce(hints, now, horizonSeconds, cellSize, safetyMargin, goal, moveSpeed, clearanceLead);
        }
        finally
        {
            hints.SolveGrids = null;
        }
    }

    /// <summary>The route grid for this question, built once per solve however many times it is asked.</summary>
    private static RouteGrid GridFor(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, DateTime now, float moveSpeed, DateTime liveBy, float floodLimit = float.MaxValue)
    {
        var kept = hints.SolveGrids;
        if (kept != null)
        {
            foreach (var known in kept)
                if (known.BuiltFor(hints, deadline, player, cellSize, margin, now, moveSpeed, liveBy, floodLimit))
                    return known;
        }

        var grid = new RouteGrid(hints, deadline, player, cellSize, margin, now, moveSpeed, liveBy, floodLimit);
        kept?.Add(grid);
        return grid;
    }

    private static SafeSpot SolveOnce(AIHints hints, DateTime now, float horizonSeconds, float cellSize, float safetyMargin, UptimeGoal? goal, float moveSpeed, float clearanceLead)
    {
        // Solve as though it were clearanceLead seconds later: zones become imminent that much sooner, and the budget
        // to escape one shrinks by the same.
        var solveNow = clearanceLead > 0f ? now.AddSeconds(clearanceLead) : now;
        var deadline = solveNow.AddSeconds(horizonSeconds);
        var player = hints.PlayerPosition;

        // Clear means clear by the safety margin, the same bar as the cell search, or the solve stops on the AOE's
        // rim. Off the floor is a reason to move too: knockbacks put players outside the arena (Quaqua).
        var offTheFloor = !hints.Bounds.Contains(hints.Center, player);

        if (!offTheFloor && !hints.InImminentDanger(player, deadline, safetyMargin) && !hints.Misplaced(player))
        {
            // Nothing is about to land, but ground that will fire at all is cheaper to leave now (Pallmagia's 30-yalm circle).
            var uptime = Regain(hints, deadline, player, cellSize, safetyMargin, goal, solveNow, moveSpeed);
            return DriftOffDoomedGround(hints, solveNow, player, cellSize, safetyMargin, goal, moveSpeed, uptime);
        }

        // Prefer somewhere reachable before the cast lands; if nothing qualifies, widen rather than freeze.
        var budget = TimeUntilDanger(hints, player, deadline, solveNow);

        // Prefer a place still clear a little past the horizon: leaving a column of Forbidden Folios' circles, the
        // nearer side is the next column to fire.
        if (TryNearestSafe(hints, deadline.AddSeconds(LookPastHorizon), solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, budget, out var spot))
            return Settle(hints, deadline, player, spot, cellSize, safetyMargin);
        if (TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, budget, out spot))
            return Settle(hints, deadline, player, spot, cellSize, safetyMargin);

        // The lead came off the budget above. Before settling for a stage, take ground clear of the whole horizon that
        // is reachable in real time by a walk nothing fires on first (Forbidden Folios).
        if (clearanceLead > 0f
            && TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, TimeUntilDanger(hints, player, deadline, now), out spot)
            && RouteIsClear(hints, player, spot, solveNow, safetyMargin, moveSpeed))
            return Settle(hints, deadline, player, spot, cellSize, safetyMargin);

        // Nothing reachable is clear of the whole horizon: take a spot clear of everything up to an earlier wave (Dark
        // Artistry's explorers explode three seconds apart). A stage must protect from something: the character is
        // in its danger, or the walk to clear ground would cross it (not Lost on the Wind's far wind arcs).
        bool? leavingIsClear = null;
        foreach (var soon in ActivationsBefore(hints, deadline, now))
        {
            if (!TryNearestSafe(hints, soon, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, budget, out spot))
                continue;
            var staged = Settle(hints, soon, player, spot, cellSize, safetyMargin);
            if (LeavesTimeToEscape(hints, staged.NeedToMove ? staged.Target : player, soon, deadline, now, safetyMargin, moveSpeed, clearanceLead, cellSize)
                && (staged.NeedToMove ? hints.InImminentDanger(player, soon, safetyMargin) : !(leavingIsClear ??= LeavingIsClear())))
                return staged;
        }

        bool LeavingIsClear()
            => TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, float.MaxValue, out var clear)
                && RouteIsClear(hints, player, clear, solveNow, safetyMargin, moveSpeed);

        if (TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed, float.MaxValue, out spot))
            return StepOutFirst(hints, spot, player, now, cellSize, safetyMargin, goal, moveSpeed) ?? Settle(hints, deadline, player, spot, cellSize, safetyMargin);
        if (safetyMargin > 0f && TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, 0f, goal, moveSpeed, float.MaxValue, out spot))
            return StepOutFirst(hints, spot, player, now, cellSize, 0f, goal, moveSpeed) ?? Settle(hints, deadline, player, spot, cellSize, 0f);

        // Nothing is clear by the lead's clock: take ground the walk reaches clean by the real one (Wyvern Piece: through
        // a Buffet line left 2.1s before it fires). Last among the clean answers, or it outscores a shorter walk that
        // keeps the lead (Elm Gigas).
        foreach (var margin in safetyMargin > 0f ? [safetyMargin, 0f] : new[] { safetyMargin })
            if (TryNearestSafe(hints, deadline, solveNow, now, player, cellSize, margin, goal, moveSpeed, float.MaxValue, out spot, allowLate: true))
                return StepOutFirst(hints, spot, player, now, cellSize, margin, goal, moveSpeed) ?? Settle(hints, deadline, player, spot, cellSize, margin);

        // Nothing is safe from the whole horizon: take the latest activation some cell is clear up to, and dodge the
        // next wave from there (Alexander's Divine Arrow covers the floor in two waves). A hold inside something firing
        // right after protects from nothing, so the first answer is kept only for when no better one turns up.
        SafeSpot? firstStage = null;
        DateTime firstStageAt = default;
        foreach (var margin in safetyMargin > 0f ? [safetyMargin, 0f] : new[] { safetyMargin })
        {
            foreach (var earlier in ActivationsBefore(hints, deadline, now))
            {
                if (!TryNearestSafe(hints, earlier, solveNow, now, player, cellSize, margin, goal, moveSpeed, float.MaxValue, out spot))
                    continue;
                var settled = Settle(hints, earlier, player, spot, cellSize, margin);
                if (firstStage == null)
                {
                    firstStage = settled;
                    firstStageAt = earlier;
                }
                if (LeavesTimeToEscape(hints, settled.NeedToMove ? settled.Target : player, earlier, deadline, now, margin, moveSpeed, clearanceLead, cellSize))
                    return settled;
            }
        }
        if (firstStage is { } stage)
            return Doorway(hints, firstStageAt, deadline, now, player, cellSize, safetyMargin, moveSpeed) ?? stage;

        // A spot the module wants held late (AIHints.HoldPositioningLate) is kept while the walk out still makes it.
        if (hints.HoldPositioningLate && hints.PositioningZones.Count != 0 && !hints.PositioningSuspended
            && HoldPositioningLate(hints, deadline, solveNow, now, player, cellSize, safetyMargin, goal, moveSpeed) is { } held)
            return held;

        // Positioning is advice, danger is not: if nothing honours both, answer the danger alone.
        if (hints.PositioningZones.Count != 0 && !hints.PositioningSuspended)
        {
            hints.PositioningSuspended = true;
            try
            {
                return Solve(hints, now, horizonSeconds, cellSize, safetyMargin, goal, moveSpeed, clearanceLead);
            }
            finally
            {
                hints.PositioningSuspended = false;
            }
        }

        // Nothing on the floor the dodge keeps to is clear: try again on half the barrier margin. Metamorph's Cyclone
        // Crossing leaves clear ground only past 23.2y of a 25y floor, outside the 23 the dodge keeps to.
        if (hints.SpareBounds is { } spare && !ReferenceEquals(hints.Bounds, spare))
        {
            var kept = hints.Bounds;
            hints.Bounds = spare;
            try
            {
                return Solve(hints, now, horizonSeconds, cellSize, safetyMargin, goal, moveSpeed, clearanceLead);
            }
            finally
            {
                hints.Bounds = kept;
            }
        }

        // Nothing can be reached clean in time. Standing still is certain to be hit, so head for the nearest ground
        // clear when it all lands, across whatever lies between (Pallmagia's Occult Missile boxes a toon in at the edge).
        if (NearestClearGround(hints, deadline, solveNow, now, player, cellSize, moveSpeed, out var clear))
            return new SafeSpot(true, true, clear, (clear - player).Normalized());

        return new SafeSpot(true, false, player, default); // nowhere in the arena is clear
    }

    /// <summary>How much longer a late hold must be able to wait and still get out, in seconds.</summary>
    private const float LateHoldStep = 0.5f;

    /// <summary>
    /// Holds the module's positioning spot if, after waiting there <see cref="LateHoldStep"/> more, a clean walk
    /// still reaches clear ground before what the spot stands in lands. Null when it does not.
    /// </summary>
    private static SafeSpot? HoldPositioningLate(AIHints hints, DateTime deadline, DateTime solveNow, DateTime now, WPos player, float cellSize, float margin, UptimeGoal? goal, float moveSpeed)
    {
        if (moveSpeed <= 0f)
            return null;
        // where to hold: on the spot, clear of everything that lands before the walk out would start
        var leaveAt = solveNow.AddSeconds(LateHoldStep);
        if (!TryNearestSafe(hints, leaveAt, solveNow, now, player, cellSize, margin, goal, moveSpeed, float.MaxValue, out var spot))
            return null;
        var held = Settle(hints, leaveAt, player, spot, cellSize, margin);
        var at = held.NeedToMove ? held.Target : player;
        var start = leaveAt.AddSeconds(held.NeedToMove ? (at - player).Length() / moveSpeed : 0f);

        // the way out, planned as though the instruction were gone
        hints.PositioningSuspended = true;
        try
        {
            var escapeBy = deadline.AddSeconds(LookPastHorizon);
            var budget = TimeUntilDanger(hints, at, escapeBy, start);
            if (budget == float.MaxValue)
                return held;                                    // nothing lands on the spot at all
            if (budget <= 0f || !TryNearestSafe(hints, escapeBy, start, now, at, cellSize, margin, goal, moveSpeed, budget, out var exit))
                return null;
            return RouteIsClear(hints, at, exit, start, margin, moveSpeed) ? held : null;
        }
        finally
        {
            hints.PositioningSuspended = false;
        }
    }

    /// <summary>The nearest ground clear of everything landing by <paramref name="deadline"/>, by straight distance,
    /// whether or not it can be reached in time.</summary>
    private static bool NearestClearGround(AIHints hints, DateTime deadline, DateTime solveNow, DateTime now, WPos player, float cellSize, float moveSpeed, out WPos best)
    {
        var grid = GridFor(hints, deadline, player, cellSize, 0f, solveNow, moveSpeed, now);
        best = player;
        var bestDistance = float.MaxValue;
        for (var gz = 0; gz < grid.Height; ++gz)
        {
            for (var gx = 0; gx < grid.Width; ++gx)
            {
                if (grid.Blocked(gx, gz) || grid.Outside(gx, gz))
                    continue;
                var p = grid.Center(gx, gz);
                if (hints.InImminentDanger(p, deadline, 0f))
                    continue;
                var d = (p - player).LengthSq();
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = p;
                }
            }
        }
        return bestDistance < float.MaxValue;
    }

    /// <summary>
    /// When the walk to clear ground is still inside a zone the character stands in when that fires, step out of
    /// the soonest such zone first, timed by the real clock (Philia's Fierce Beating in Holminster). Null when the
    /// walk gets out of everything in time.
    /// </summary>
    private static SafeSpot? StepOutFirst(AIHints hints, SafeSpot spot, WPos player, DateTime now, float cellSize, float margin, UptimeGoal? goal, float moveSpeed)
    {
        if (moveSpeed <= 0f || !spot.NeedToMove)
            return null;
        var first = spot.Route is { Count: > 0 } route ? route[0] : spot.Target;
        var delta = first - player;
        var distance = delta.Length();
        if (distance < 0.01f)
            return null;
        var dir = delta / distance;

        var trapped = DateTime.MaxValue;
        foreach (var z in hints.ForbiddenZones)
        {
            if (z.Activation <= now || z.Activation >= trapped || !z.Contains(player))
                continue;
            var along = 0f;
            while (along < distance && z.Contains(player + (dir * along)))
                along += 0.25f;
            if (along / moveSpeed >= (float)(z.Activation - now).TotalSeconds)
                trapped = z.Activation; // still inside it when it fires
        }
        if (trapped == DateTime.MaxValue)
            return null;

        var budget = (float)(trapped - now).TotalSeconds;
        foreach (var m in margin > 0f ? [margin, 0f] : new[] { margin })
            if (TryNearestSafe(hints, trapped, now, now, player, cellSize, m, goal, moveSpeed, budget, out var step) && step.NeedToMove)
                return step;
        return null;
    }

    /// <summary>
    /// Where to wait for <paramref name="soon"/> when no wait leaves time to get out of what fires after it: the
    /// reachable clear spot nearest ground clear of the next wave (Blot's columns of 15y circles, two seconds
    /// apart). Null when nothing fires after it inside the horizon, or no such spot exists.
    /// </summary>
    private static SafeSpot? Doorway(AIHints hints, DateTime soon, DateTime deadline, DateTime now, WPos player, float cellSize, float margin, float moveSpeed)
    {
        var next = FirstWaveOn(hints, player, soon, deadline, 0f);
        if (next == DateTime.MaxValue)
            return null;

        var floor = hints.Bounds.LatticeInside(hints.Center, cellSize, out var steps);
        foreach (var m in margin > 0f ? [margin, 0f] : new[] { margin })
        {
            var exits = ExitsAfter(hints, soon, next, now, m, cellSize, floor, steps);
            if (exits.Count == 0)
                continue;

            // the walk to the door is along clear ground, so it is timed by the clock, not the solve's lead
            var reach = moveSpeed * MathF.Max((float)(soon - now).TotalSeconds - DoorwaySlackSeconds, 0f);
            var best = player;
            var bestScore = hints.InImminentDanger(player, soon, m) ? float.MaxValue : exits.NearestTo(player);
            var r = hints.Bounds.Extent;
            var i = 0;
            for (var x = -r; x <= r; x += cellSize, ++i)
            {
                var j = 0;
                for (var z = -r; z <= r; z += cellSize, ++j)
                {
                    var door = hints.Center + new WDir(x, z);
                    var walk = (door - player).Length();
                    if (walk > reach || !floor[(i * steps) + j] || hints.InObstacle(door) || hints.InImminentDanger(door, soon, m))
                        continue;
                    // even standing on an exit, a door this far away cannot beat the best one
                    if (DoorwayWalkWeight * walk >= bestScore)
                        continue;
                    var score = exits.NearestTo(i, j, door, bestScore - (DoorwayWalkWeight * walk)) + DoorwayWalkWeight * walk;
                    // The walk to a winning door must be clear too, and one that starts beside a zone may not cross it
                    // as though it were leaving (Elm Gigas's Ancient Aero line).
                    if (score < bestScore && hints.WalkIsClear(player, door, now, m, moveSpeed, leavingMargin: 0f))
                    {
                        bestScore = score;
                        best = door;
                    }
                }
            }
            if (bestScore == float.MaxValue)
                continue;
            return (best - player).LengthSq() <= cellSize * cellSize * 0.25f
                ? SafeSpot.Stay
                : new SafeSpot(true, true, best, (best - player).Normalized());
        }
        return null;
    }

    /// <summary>How long before the wave the walk to the door has to be done.</summary>
    private const float DoorwaySlackSeconds = 0.5f;

    /// <summary>What a yalm walked to the door costs against a yalm saved on the way out: there is time to walk
    /// before the wave and none after it.</summary>
    private const float DoorwayWalkWeight = 0.1f;

    /// <summary>Clear of the next wave (what fires after <paramref name="soon"/>, up to <paramref name="next"/>) and of
    /// whatever already stands on the ground. The wave at <paramref name="soon"/> will have fired: its ground is open.</summary>
    private static bool ClearOfNextWave(AIHints hints, WPos p, DateTime soon, DateTime next, DateTime now, float margin)
    {
        foreach (var z in hints.ForbiddenZones)
            if ((z.Activation <= now || z.Activation > soon && z.Activation <= next) && AIHints.Touches(z, p, margin))
                return false;
        return true;
    }

    /// <summary>How far ahead ground counts as "going to fire", in seconds. Past this it is scenery, like a
    /// persistent voidzone.</summary>
    private const float DriftLookAhead = 30f;

    /// <summary>How far clear ground has to be, in yalms, before leaving early is worth it: Pallmagia's 30-yalm
    /// circle needs fifteen yalms of walking.</summary>
    private const float DriftMinEscape = 10f;

    /// <summary>The most it will walk for something that is not urgent yet, in yalms.</summary>
    private const float DriftMaxWalk = 30f;

    /// <summary>Steps off ground that will fire while that is still cheap; otherwise returns
    /// <paramref name="fallback"/>, the uptime answer.</summary>
    private static SafeSpot DriftOffDoomedGround(AIHints hints, DateTime now, WPos player, float cellSize, float margin, UptimeGoal? goal, float moveSpeed, SafeSpot fallback)
    {
        var underfoot = hints.SecondsUntilDangerAt(player, now, margin);
        if (underfoot > DriftLookAhead)
            return fallback;

        // Ground that stays clear for the whole look-ahead, scored the usual way.
        if (!TryNearestSafe(hints, now.AddSeconds(DriftLookAhead), now, now, player, cellSize, margin, goal, moveSpeed, float.MaxValue, out var clear))
            return fallback;
        if (!clear.NeedToMove || !clear.Found)
            return fallback;
        var walk = (clear.Target - player).Length();
        if (walk <= DriftMinEscape || walk > DriftMaxWalk)
            return fallback;

        // Never toward what we are fighting: a boss may stand in a permanently lethal core. Safe ground that lies
        // inward is left to the ordinary dodge once the zone is imminent.
        if (goal is { } g)
        {
            if ((clear.Target - g.Target).Length() < (player - g.Target).Length() - 0.01f)
                return fallback;

            // Nor out of a band the character is standing in.
            if ((player - g.Target).Length() <= g.Range && (clear.Target - g.Target).Length() > g.Range)
                return fallback;
        }

        return clear;
    }

    /// <summary>Distinct activation instants inside the horizon, latest first: candidate deadlines for a staged
    /// dodge. Counted from the real clock, so the lead does not stop a wave about to fire being a stage (Quarried
    /// Away's cone waves).</summary>
    private static List<DateTime> ActivationsBefore(AIHints hints, DateTime deadline, DateTime now)
    {
        var times = new List<DateTime>();
        foreach (var z in hints.ForbiddenZones)
            if (z.Activation > now && z.Activation < deadline && !times.Contains(z.Activation))
                times.Add(z.Activation);
        times.Sort();
        times.Reverse();
        return times;
    }

    /// <summary>
    /// A stage is only a plan if, once the wave at <paramref name="soon"/> has fired, the character can still walk
    /// out of whatever else covers <paramref name="at"/> before that fires. The Ghimlyt Dark: clear of two Ceruleum
    /// Tank bursts due in 2.05s, 2.5 yalms inside Angry Salamander due in 2.10s.
    /// </summary>
    private static bool LeavesTimeToEscape(AIHints hints, WPos at, DateTime soon, DateTime deadline, DateTime now, float margin, float moveSpeed, float lead, float cellSize)
    {
        // The first wave that lands where the stage puts the character, not the next to land anywhere (Elm Gigas).
        var next = FirstWaveOn(hints, at, soon, deadline, margin);
        if (next == DateTime.MaxValue)
            return true;
        // the way out is to ground clear of the whole wave: the nearest edge of one of Blot's circles is inside the next
        var reach = ((float)(next - soon).TotalSeconds - lead) * moveSpeed;
        if (reach < 0f)
            return false;
        var exits = new List<WPos>();
        for (var x = -reach; x <= reach; x += cellSize)
        {
            for (var z = -reach; z <= reach; z += cellSize)
            {
                var p = at + new WDir(x, z);
                if (x * x + z * z <= reach * reach && hints.Bounds.Contains(hints.Center, p) && !hints.InObstacle(p)
                    && ClearOfNextWave(hints, p, soon, next, now, margin))
                    exits.Add(p);
            }
        }
        // The way there must be clear of what fires between the two (Heretic's Fork: through Thumbscrew's lane).
        exits.Sort((a, b) => (a - at).LengthSq().CompareTo((b - at).LengthSq()));
        for (var i = 0; i < exits.Count && i < EscapeWalksTried; ++i)
            if (EscapeWalkIsClear(hints, at, exits[i], soon, next, now, margin, moveSpeed))
                return true;
        return false;
    }

    /// <summary>How many of the nearest exits <see cref="LeavesTimeToEscape"/> tries a walk to before giving up.</summary>
    private const int EscapeWalksTried = 24;

    /// <summary>
    /// After <paramref name="soon"/> has fired, does the straight walk get clear of everything that fires on the way?
    /// What fired by then is open ground, what already stands is not, and what covers the start is being left.
    /// </summary>
    private static bool EscapeWalkIsClear(AIHints hints, WPos from, WPos to, DateTime soon, DateTime next, DateTime now, float margin, float moveSpeed)
    {
        var delta = to - from;
        var distance = delta.Length();
        if (distance < 0.01f || moveSpeed <= 0f)
            return true;
        var step = delta / distance;
        var samples = Math.Clamp((int)MathF.Ceiling(distance / 2f), 1, 16);
        for (var i = 1; i <= samples; ++i)
        {
            var along = distance * i / samples;
            var p = from + (step * along);
            var reached = soon.AddSeconds(along / moveSpeed + 0.3d);
            foreach (var z in hints.ForbiddenZones)
            {
                var standing = z.Activation <= now;
                if (!standing && (z.Activation <= soon || z.Activation >= next || z.Activation > reached))
                    continue;
                if (AIHints.Touches(z, p, margin) && !AIHints.Touches(z, from, margin))
                    return false;
            }
        }
        return true;
    }

    /// <summary>The first activation after <paramref name="soon"/>, inside the horizon, of a zone that touches
    /// <paramref name="at"/>; <see cref="DateTime.MaxValue"/> when none does.</summary>
    private static DateTime FirstWaveOn(AIHints hints, WPos at, DateTime soon, DateTime deadline, float margin)
    {
        var first = DateTime.MaxValue;
        foreach (var z in hints.ForbiddenZones)
            if (z.Activation > soon && z.Activation <= deadline && z.Activation < first && AIHints.Touches(z, at, margin))
                first = z.Activation;
        return first;
    }

    /// <summary>Cells of the floor clear of the next wave once <paramref name="soon"/> has fired (<see cref="ClearOfNextWave"/>).</summary>
    private static ExitLattice ExitsAfter(AIHints hints, DateTime soon, DateTime next, DateTime now, float margin, float cellSize, bool[] floor, int steps)
    {
        var r = hints.Bounds.Extent;
        var exits = new ExitLattice(steps, cellSize);
        var i = 0;
        for (var x = -r; x <= r; x += cellSize, ++i)
        {
            var j = 0;
            for (var z = -r; z <= r; z += cellSize, ++j)
            {
                var p = hints.Center + new WDir(x, z);
                exits.Set(i, j, p, floor[(i * steps) + j] && !hints.InObstacle(p) && ClearOfNextWave(hints, p, soon, next, now, margin));
            }
        }
        return exits;
    }

    /// <summary>
    /// The ground clear of the next wave, on the lattice <see cref="Doorway"/> walks: the point at (i, j) is the same
    /// <see cref="WPos"/> as the door at (i, j). The nearest exit is searched ring by ring outward, since there are
    /// thousands of doors and exits (Blot's six 15y circles).
    /// </summary>
    private sealed class ExitLattice(int size, float cell)
    {
        private readonly WPos[] at = new WPos[size * size];
        private readonly bool[] exit = new bool[size * size];

        public int Count { get; private set; }

        public void Set(int i, int j, WPos p, bool isExit)
        {
            var c = (i * size) + j;
            this.at[c] = p;
            this.exit[c] = isExit;
            if (isExit)
                ++this.Count;
        }

        /// <summary>How far the nearest exit is from any point, measured against all of them.</summary>
        public float NearestTo(WPos from)
        {
            var bestSq = float.MaxValue;
            for (var c = 0; c < this.at.Length; ++c)
                if (this.exit[c])
                    bestSq = MathF.Min(bestSq, (this.at[c] - from).LengthSq());
            return bestSq == float.MaxValue ? float.MaxValue : MathF.Sqrt(bestSq);
        }

        /// <summary>How far the nearest exit is from the lattice point (i, j), which is <paramref name="from"/>: exact
        /// within <paramref name="worth"/>, otherwise some number beyond it.</summary>
        public float NearestTo(int i, int j, WPos from, float worth)
        {
            var bestSq = float.MaxValue;
            for (var k = 0; k < size; ++k)
            {
                // nothing on ring k is nearer than k cells along one axis; a whole cell is kept spare for rounding
                var nearest = (k - 1) * cell;
                if (nearest > 0f && (nearest * nearest > bestSq || nearest > worth + 0.01f))
                    break;
                for (var di = -k; di <= k; ++di)
                {
                    var ii = i + di;
                    if (ii < 0 || ii >= size)
                        continue;
                    // the ring's top and bottom rows whole, its sides only at their two ends
                    var step = di == -k || di == k ? 1 : 2 * k;
                    for (var dj = -k; dj <= k; dj += step)
                    {
                        var jj = j + dj;
                        if (jj < 0 || jj >= size)
                            continue;
                        var c = (ii * size) + jj;
                        if (this.exit[c])
                            bestSq = MathF.Min(bestSq, (this.at[c] - from).LengthSq());
                    }
                }
            }
            return bestSq == float.MaxValue ? float.MaxValue : MathF.Sqrt(bestSq);
        }
    }

    /// <summary>Seconds before the ground underfoot turns lethal: a destination has to be reachable inside that.</summary>
    private static float TimeUntilDanger(AIHints hints, WPos player, DateTime deadline, DateTime now)
    {
        var soonest = float.MaxValue;
        foreach (var z in hints.ForbiddenZones)
        {
            if (z.Activation > deadline || !z.Contains(player))
                continue;
            soonest = MathF.Min(soonest, MathF.Max((float)(z.Activation - now).TotalSeconds, 0f));
        }

        return soonest;
    }

    /// <summary>
    /// Nothing is about to hit, so close the distance back to the target. Stays put when in position, with nothing
    /// to return to, or when no safe cell reaches the goal (a boss standing in a permanently lethal disc).
    /// </summary>
    private static SafeSpot Regain(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, UptimeGoal? goal, DateTime now = default, float moveSpeed = 0f)
    {
        if (goal is not { } g || g.Range <= 0f)
            return SafeSpot.Stay;
        var standing = (player - g.Target).Length();
        if (standing <= g.Range && standing >= g.MinRange && g.Satisfied(player))
            return SafeSpot.Stay;

        // Three passes, tightest first: well inside the side, then on it, then any side. A weight cannot say "the wrong
        // side only when the right one is unreachable". The aim is the preferred ring, not the band's edge, where the
        // boss's next step puts the character out again.
        var (aimLow, aimHigh) = g.Aim;
        var aim = g with { MinRange = aimLow, Range = aimHigh };
        var pick = Nearest(hints, deadline, player, cellSize, margin, aim, SideRule.Inside)
            ?? Nearest(hints, deadline, player, cellSize, margin, aim, SideRule.OnSide)
            ?? Nearest(hints, deadline, player, cellSize, margin, aim, SideRule.Any);
        if (pick is not { } back)
            return SafeSpot.Stay;

        // A straight walk can leave a notched floor (the fire between Lauda's west nubs): then go round by the grid.
        if (back.NeedToMove && back.Found && !RouteStaysOnFloor(hints, player, [back.Target]))
        {
            var route = GridFor(hints, deadline, player, cellSize, margin, now, moveSpeed, now).Route(player, back.Target);
            back = back with { Direction = (route[0] - player).Normalized(), Waypoint = route[0], Route = route };
        }

        // Uptime is never worth walking through a telegraph: the walk back after a knockback can cross an AOE (Elm
        // Gigas's Topaz Ray). The walk resumes when the way clears.
        if (back.NeedToMove && back.Found && now != default
            && !RouteIsClear(hints, player, back, now, margin, moveSpeed))
        {
            // Ground already live never clears: where the module asks, take the way round it, if that is clear.
            if (hints.WalkBackAroundLiveGround && back.Route == null && CrossesLiveGround(hints, player, back.Target, now, margin)
                && GridFor(hints, deadline, player, cellSize, margin, now, moveSpeed, now).Route(player, back.Target) is { Count: > 0 } round)
            {
                // Judged on half the margin: the straight legs between the grid's corners cut a little inside it.
                var detour = back with { Direction = (round[0] - player).Normalized(), Waypoint = round[0], Route = round };
                if (RouteIsClear(hints, player, detour, now, margin * 0.5f, moveSpeed))
                    return detour;
            }
            return SafeSpot.Stay;
        }
        return back;
    }

    /// <summary>Does the straight walk pass within <paramref name="margin"/> of ground that is already live (untimed, or
    /// past its time)?</summary>
    private static bool CrossesLiveGround(AIHints hints, WPos from, WPos to, DateTime now, float margin)
    {
        var delta = to - from;
        var steps = Math.Max(1, (int)MathF.Ceiling(delta.Length() / 0.5f));
        foreach (var z in hints.ForbiddenZones)
        {
            if (z.Activation > now)
                continue;
            for (var i = 0; i <= steps; ++i)
                if (z.ShapeDistance.Distance(from + (delta * ((float)i / steps))) <= margin)
                    return true;
        }
        return false;
    }

    /// <summary>How strictly a regain pass reads the positional.</summary>
    private enum SideRule
    {
        Any,
        OnSide,
        Inside,
    }

    private static SafeSpot? Nearest(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, UptimeGoal g, SideRule rule)
    {
        var center = hints.Center;
        var reach = hints.Bounds.Extent;
        var best = player;
        var bestCost = float.MaxValue;
        var found = false;

        for (var x = center.X - reach; x <= center.X + reach; x += cellSize)
        {
            for (var z = center.Z - reach; z <= center.Z + reach; z += cellSize)
            {
                var p = new WPos(x, z);
                var reachOf = (p - g.Target).Length();
                if (reachOf > g.Range || reachOf < g.MinRange)
                    continue;                                  // only cells that actually restore the band
                if (rule == SideRule.OnSide && !g.Satisfied(p))
                    continue;
                if (rule == SideRule.Inside && !g.SatisfiedInside(p))
                    continue;
                if (!hints.Bounds.Contains(center, p))
                    continue;
                if (hints.InImminentDanger(p, deadline, margin) || hints.Misplaced(p))
                    continue;

                var cost = (p - player).LengthSq();             // nearest such cell: the shortest walk back
                cost -= AnchorBonus(g, p);                      // ... favouring a spot we can switch side from
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = p;
                    found = true;
                }
            }
        }

        if (!found)
            return null;

        // Within a cell of the best is close enough only for a character already in the ring: one short of it would
        // never finish the walk.
        var standing = (player - g.Target).Length();
        var inRing = standing >= g.MinRange && standing <= g.Range;
        return (best - player).LengthSq() > cellSize * cellSize || !inRing
            ? new SafeSpot(true, true, best, (best - player).Normalized())
            : SafeSpot.Stay;
    }

    /// <summary>Is every leg of the spot's route walkable before anything on it fires?</summary>
    private static bool RouteIsClear(AIHints hints, WPos player, SafeSpot spot, DateTime now, float margin, float moveSpeed)
        => RouteIsClear(hints, player, spot.Route ?? [spot.Target], now, margin, moveSpeed);

    /// <summary>Is every leg of <paramref name="route"/>, walked from <paramref name="player"/>, clear before anything on
    /// it fires? Each leg is timed from when the walk reaches its start.</summary>
    /// <param name="pendingStartCounts">As for <see cref="AIHints.WalkIsClear"/>.</param>
    public static bool RouteIsClear(AIHints hints, WPos player, IReadOnlyList<WPos> route, DateTime now, float margin, float moveSpeed, bool pendingStartCounts = false)
    {
        var from = player;
        var elapsed = 0f;
        foreach (var corner in route)
        {
            if (!hints.WalkIsClear(from, corner, now.AddSeconds(elapsed), margin, moveSpeed, pendingStartCounts: pendingStartCounts))
                return false;
            elapsed += moveSpeed > 0f ? (corner - from).Length() / moveSpeed : 0f;
            from = corner;
        }

        return true;
    }

    /// <summary>How far <paramref name="at"/> is from a route walked from <paramref name="start"/>.</summary>
    public static float DistanceFromRoute(WPos start, IReadOnlyList<WPos> route, WPos at)
    {
        var from = start;
        var best = float.MaxValue;
        foreach (var corner in route)
        {
            best = MathF.Min(best, DistanceToSegment(at, from, corner));
            from = corner;
        }

        return best;
    }

    /// <summary>
    /// Has a push taken a walker off its committed route into something about to fire, which the committed walk does
    /// not leave in time while <paramref name="fresh"/> does? The hold's own check skips what a walk starts inside
    /// (Atlas Carbuncle's Stampede onto a Topaz Ray).
    /// </summary>
    public static bool PushedIntoDanger(AIHints hints, WPos player, WPos committedFrom, IReadOnlyList<WPos> committed, IReadOnlyList<WPos> fresh, DateTime now, DateTime deadline, float margin, float moveSpeed)
        => DistanceFromRoute(committedFrom, committed, player) >= PushedYalms
            && hints.InImminentDanger(player, deadline, margin)
            && !RouteIsClear(hints, player, RouteAhead(committedFrom, committed, player), now, margin, moveSpeed, pendingStartCounts: true)
            && RouteIsClear(hints, player, fresh, now, margin, moveSpeed, pendingStartCounts: true);

    /// <summary>Further than this from its committed route, a walker was pushed; walking the route never strays so far.</summary>
    public const float PushedYalms = 3f;

    /// <summary>
    /// The corners of <paramref name="route"/> still ahead of a walker now at <paramref name="at"/> that set out from
    /// <paramref name="start"/>: those from the end of the leg it is nearest to. At a corner, the later leg wins.
    /// </summary>
    public static List<WPos> RouteAhead(WPos start, IReadOnlyList<WPos> route, WPos at)
    {
        var from = start;
        var leg = 0;
        var best = float.MaxValue;
        for (var i = 0; i < route.Count; ++i)
        {
            var d = DistanceToSegment(at, from, route[i]);
            if (d <= best)
            {
                best = d;
                leg = i;
            }
            from = route[i];
        }

        var ahead = new List<WPos>(route.Count - leg);
        for (var i = leg; i < route.Count; ++i)
            ahead.Add(route[i]);
        return ahead;
    }

    /// <summary>How far apart <see cref="RouteStaysOnFloor"/> samples a leg: a quarter of the finest grid cell.</summary>
    private const float FloorSampleYalms = 0.25f;

    /// <summary>
    /// Does every leg of <paramref name="route"/> stay on the floor and out of obstacles? A route kept from an
    /// earlier frame may not, once a knockback has moved the walker (Lauda's 40y push). True from off the floor:
    /// every way back in crosses outside ground.
    /// </summary>
    public static bool RouteStaysOnFloor(AIHints hints, WPos player, IReadOnlyList<WPos> route)
    {
        if (!hints.Bounds.Contains(hints.Center, player) || hints.InObstacle(player))
            return true;
        var from = player;
        foreach (var corner in route)
        {
            var d = corner - from;
            var steps = (int)MathF.Ceiling(d.Length() / FloorSampleYalms);
            for (var s = 1; s <= steps; ++s)
            {
                var p = from + (d * ((float)s / steps));
                if (!hints.Bounds.Contains(hints.Center, p) || hints.InObstacle(p))
                    return false;
            }
            from = corner;
        }

        return true;
    }

    private static float DistanceToSegment(WPos p, WPos a, WPos b)
    {
        var ab = b - a;
        var len = ab.LengthSq();
        var t = len > 0f ? Math.Clamp((p - a).Dot(ab) / len, 0f, 1f) : 0f;
        return (p - (a + (ab * t))).Length();
    }

    /// <summary>
    /// When the best reachable cell is the one underfoot, hold, provided the spot underfoot clears the same bar the
    /// search used, margin included.
    /// </summary>
    private static SafeSpot Settle(AIHints hints, DateTime deadline, WPos player, SafeSpot spot, float cellSize, float margin)
        => (spot.Target - player).LengthSq() <= cellSize * cellSize && !hints.InImminentDanger(player, deadline, margin) && !hints.Misplaced(player)
            ? SafeSpot.Stay
            : spot;

    /// <summary>How much further the dodge will walk to land inside a goal zone, in yalms, at full goal weight.</summary>
    private const float GoalWorthYalms = 2f;

    /// <summary>
    /// What a yalm outside the useful band costs against a yalm of travel: 4 is the least that brings a dodge from
    /// 10y out to the edge of melee, and 8 does no better.
    /// </summary>
    private const float UptimeWeight = 4f;

    /// <summary>
    /// What the wrong side of the target costs, in yards² of extra walking: enough to break a tie, never enough to
    /// send the character across the arena for a flank.
    /// </summary>
    private const float PositionalPenalty = 16f;

    /// <summary>
    /// Room enough, in yalms: about what survives a step of server lag, the character's own hitbox and an AOE a
    /// little larger than drawn.
    /// </summary>
    private const float ClearanceFloor = 4f;

    /// <summary>
    /// What a missing yalm of clearance costs, against a yalm outside the uptime band (<see cref="UptimeWeight"/>).
    /// Above about 1, so the character leaves the narrow end of Accept No Imitators' wedge; under 3, where
    /// Pallmagia's Roulette loses melee range in its one-yalm sliver.
    /// </summary>
    private const float ClearanceWeight = 2f;

    /// <summary>What standing where the next positional is cheap to reach is worth, in yards² of walking.</summary>
    private const float AnchorBias = 6f;

    /// <summary>Degrees of slop around the preferred bearing that still counts as well-placed.</summary>
    private const float AnchorToleranceDeg = 20f;

    private static float AnchorBonus(UptimeGoal g, WPos p)
    {
        if (g.DegreesFromPreferredStand(p) is not { } deg || deg > AnchorToleranceDeg)
            return 0f;
        return AnchorBias * (1f - (deg / AnchorToleranceDeg)); // strongest on the anchor, fading to nothing
    }

    /// <param name="allowLate">Also take ground whose route is late only by the clearance lead (see
    /// <see cref="RouteGrid.LateByTheLead"/>).</param>
    private static bool TryNearestSafe(AIHints hints, DateTime deadline, DateTime now, DateTime realNow, WPos player, float cellSize, float margin, UptimeGoal? goal, float moveSpeed, float timeBudget, out SafeSpot spot, bool allowLate = false)
    {
        // On a floor bigger than a dodge can cross, look near first: searching all of it is what a solve costs. Only a
        // search with no budget, or a longer one, goes on to the whole floor.
        if (hints.Bounds.Extent > BigFloorExtent)
        {
            if (TryNearestSafeWithin(hints, deadline, now, realNow, player, cellSize, margin, goal, moveSpeed, timeBudget, DodgeReach, out spot, allowLate))
                return true;
            if (moveSpeed > 0f && timeBudget != float.MaxValue && timeBudget * moveSpeed <= DodgeReach)
                return false;
        }
        return TryNearestSafeWithin(hints, deadline, now, realNow, player, cellSize, margin, goal, moveSpeed, timeBudget, float.MaxValue, out spot, allowLate);
    }

    /// <summary>A floor reaching further than this from its middle is searched near the player first.</summary>
    public const float BigFloorExtent = 40f;

    /// <summary>How far along a route that near search looks: seven seconds' run, more than any dodge's budget.</summary>
    public const float DodgeReach = 40f;

    private static bool TryNearestSafeWithin(AIHints hints, DateTime deadline, DateTime now, DateTime realNow, WPos player, float cellSize, float margin, UptimeGoal? goal, float moveSpeed, float timeBudget, float reach, out SafeSpot spot, bool allowLate)
    {
        var hasGoals = hints.GoalZones.Count > 0;
        var found = false;
        var best = player;
        var bestCost = float.MaxValue;

        // The grid says which cells can be walked to: a safe wedge nothing reaches is not considered at all.
        var grid = GridFor(hints, deadline, player, cellSize, margin, now, moveSpeed, realNow, reach);

        for (var gz = 0; gz < grid.Height; ++gz)
        {
            for (var gx = 0; gx < grid.Width; ++gx)
            {
                // Outside as well as blocked: the cell underfoot is force-unblocked so a character off the floor can
                // be routed, and must not then count as a place to stand.
                if (grid.Blocked(gx, gz) || grid.Outside(gx, gz) || grid.Risky(gx, gz))
                    continue;

                var p = grid.Center(gx, gz);
                if (float.IsInfinity(grid.CostAt(gx, gz)))
                    continue;                                   // nothing walks there from here

                // Safe ground behind something that fires before the walk is across it is not safe: getting there is
                // the hit. Refusing it leaves a stage to answer the first wave first (Alabaster Blade's pocket).
                if (grid.WalksIntoAHit(gx, gz) || (!allowLate && grid.LateByTheLead(gx, gz)))
                    continue;
                if (hints.Misplaced(p))
                    continue;                                   // not where the module asked us to stand

                // Scored on displacement, routed on cost: the route's danger penalty is worth several yalms a step
                // and would swamp the weights below.
                var travel = (p - player).Length();
                if (moveSpeed > 0f && timeBudget != float.MaxValue && travel / moveSpeed > timeBudget)
                    continue;                                   // cannot get there before it lands

                // Prefer ground with room around it: everything here already passed the margin.
                var shortfall = ClearanceFloor - hints.ClearanceAt(p, deadline, ClearanceFloor);

                // Each character's own taste among cells of similar cost, but only among cells with room around them.
                if (hints.LandingSpread > 0f && shortfall <= ClearanceFloor - RoomyYalms)
                    travel -= LandingSpread.Discount(hints, p, travel, moveSpeed > 0f && timeBudget != float.MaxValue ? (timeBudget * moveSpeed) - travel : float.MaxValue);

                // cost is travel distance, discounted for cells inside goal zones (a gentle attractor)
                if (hasGoals)
                    travel = MathF.Max(travel - (hints.GoalScore(p) * GoalWorthYalms), 0f);
                var cost = travel * travel;
                if (shortfall > 0f)
                    cost += shortfall * shortfall * ClearanceWeight;

                // ... and increased the further the cell sits from the uptime target
                if (goal is { } g)
                {
                    var excess = g.ExcessRange(p);
                    cost += excess * excess * UptimeWeight;
                    if (!g.Satisfied(p))
                        cost += PositionalPenalty;
                    cost -= AnchorBonus(g, p);
                }

                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = p;
                    found = true;
                }
            }
        }

        if (!found)
        {
            spot = default;
            return false;
        }

        // Steer at the route's first corner past the cell underfoot: a further one would cut through the puddles the
        // route keeps clear of.
        var route = grid.Route(player, best);
        // the route ends on the cell; the character ends in the middle of the gap the cell is in
        var stand = MiddleOfTheGap(hints, deadline, best, cellSize);
        if (stand != best && route.Count > 0)
            route[^1] = stand;
        var waypoint = route[^1];
        foreach (var corner in route)
        {
            if ((corner - player).Length() > cellSize * 0.5f)
            {
                waypoint = corner;
                break;
            }
        }
        spot = new SafeSpot(true, true, stand, (waypoint - player).Normalized(), waypoint, route);
        return true;
    }

    /// <summary>A spot with this much room around it is taken as the grid gives it.</summary>
    private const float RoomyYalms = 1f;

    /// <summary>
    /// In a gap thinner than the grid, the roomiest point within a cell of the one chosen; the cell itself where it
    /// already has <see cref="RoomyYalms"/> around it. Accept No Imitators leaves wedges about 1.3y across, where a
    /// cell can have 0.10y of room and a point half a yalm from it 0.66y.
    /// </summary>
    private static WPos MiddleOfTheGap(AIHints hints, DateTime deadline, WPos cell, float cellSize)
    {
        var best = cell;
        var room = Room(hints, deadline, cell);
        if (room >= RoomyYalms)
            return cell;
        const int Steps = 4;   // a quarter of a cell
        for (var dz = -Steps; dz <= Steps; ++dz)
        {
            for (var dx = -Steps; dx <= Steps; ++dx)
            {
                var p = cell + new WDir(dx * cellSize / Steps, dz * cellSize / Steps);
                // danger asked outright as well: a zone that cannot measure a distance adds no room, and still fires
                if (hints.Misplaced(p) || hints.InImminentDanger(p, deadline))
                    continue;
                var r = Room(hints, deadline, p);
                if (r > room + 0.01f)
                {
                    room = r;
                    best = p;
                }
            }
        }
        return best;
    }

    /// <summary>Room around a point up to <see cref="RoomyYalms"/>: to the nearest zone, and to the arena's edge.</summary>
    private static float Room(AIHints hints, DateTime deadline, WPos p)
    {
        var room = hints.ClearanceAt(p, deadline, RoomyYalms);
        // the edge has no distance to ask for: step out a quarter yalm at a time, eight ways
        for (var r = 0.25f; r <= room; r += 0.25f)
        {
            for (var i = 0; i < 8; ++i)
            {
                if (!hints.Bounds.Contains(hints.Center, p + (r * (45f * i).Degrees().ToDirection())))
                    return r - 0.25f;
            }
        }
        return room;
    }
}
