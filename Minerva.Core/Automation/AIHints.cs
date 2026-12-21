namespace Minerva;

/// <summary>A danger area the AI keeps out of, resolving at <see cref="Activation"/>.</summary>
public readonly struct ForbiddenZone
{
    public readonly ShapeDistance ShapeDistance;
    public readonly DateTime Activation;
    public readonly ulong Source;

    // The shape's bounding circle; an infinite radius when it has none.
    private readonly WPos boundCenter;
    private readonly float boundRadius;

    public ForbiddenZone(ShapeDistance shapeDistance, DateTime activation, ulong source = default)
    {
        this.ShapeDistance = shapeDistance;
        this.Activation = activation;
        this.Source = source;
        (this.boundCenter, this.boundRadius) = shapeDistance.Bounds() ?? (default, float.PositiveInfinity);
    }

    public bool Contains(WPos p) => this.ShapeDistance.Distance(p) <= 0f;

    /// <summary>Is the point certainly further than <paramref name="reach"/> from the zone? Judged by the bounding
    /// circle only, so false says nothing.</summary>
    internal bool Beyond(WPos p, float reach)
    {
        var r = this.boundRadius + reach + 0.01f;
        return r < 0f || (p - this.boundCenter).LengthSq() > r * r;
    }

    /// <summary>The cells of a grid that the zone could reach within <paramref name="reach"/>: all of them when it cannot say.</summary>
    internal void CellRange(WPos origin, float cell, int width, int height, float reach, out int x0, out int x1, out int z0, out int z1)
    {
        (x0, x1, z0, z1) = (0, width - 1, 0, height - 1);
        if (float.IsPositiveInfinity(this.boundRadius))
            return;
        var r = this.boundRadius + reach + 0.01f;
        if (r < 0f)
        {
            (x0, x1) = (0, -1);
            return;
        }
        x0 = Math.Max(x0, (int)MathF.Floor((this.boundCenter.X - r - origin.X) / cell));
        x1 = Math.Min(x1, (int)MathF.Ceiling((this.boundCenter.X + r - origin.X) / cell));
        z0 = Math.Max(z0, (int)MathF.Floor((this.boundCenter.Z - r - origin.Z) / cell));
        z1 = Math.Min(z1, (int)MathF.Ceiling((this.boundCenter.Z + r - origin.Z) / cell));
    }
}

/// <summary>
/// Per-frame input to the auto-dodge: the player, the arena and the danger zones the module's components added.
/// The targeting, goal-zone, predicted-damage and special-mode members mirror BossmodReborn's AIHints (BSD-3; see
/// THIRD-PARTY-NOTICES.txt) so ported modules compile.
/// </summary>
public sealed class AIHints
{
    /// <summary>A hostile actor a module flags as a (potential) target, with a priority.</summary>
    public sealed class Enemy(Actor actor, int priority = 0, bool shouldBeTanked = false)
    {
        public const int PriorityForbidden = int.MinValue; // must not be attacked
        public const int PriorityInvincible = int.MinValue + 1; // currently invincible
        public const int PriorityUndesirable = -1; // attackable, but something else should be hit first
        public const int PriorityPointless = -1;           // no reason to attack

        public readonly Actor Actor = actor;
        public int Priority = priority;
        public bool ShouldBeTanked = shouldBeTanked;
        public bool ShouldBeInterrupted;
        public bool ShouldBeStunned;
        public bool ShouldBeDispelled;

        // Tank-AI intent, kept so ported modules compile; nothing reads these.
        public float AttackStrength = 0.05f;
        public WPos DesiredPosition = actor.Position;
        public Angle DesiredRotation = actor.Rotation;
        public float TankDistance = 2f;
        public bool PreferProvoking;
        public bool ForbidDOTs;
        public bool StayAtLongRange;

        /// <summary>Autoattacking this enemy hurts you back.</summary>
        public bool Spikes;

        /// <summary>Setting this true also lifts <see cref="Priority"/> out of negative territory.</summary>
        public bool ShouldBeTargeted
        {
            get;
            set
            {
                field = value;
                if (value)
                    this.Priority = Math.Max(0, this.Priority);
            }
        }
    }

    public enum SpecialMode { Normal, Pyretic, Freezing, Misdirection, NoMovement }

    // Invulnerability: a hit only an invulnerability survives (a wild charge's front player). Announced beside its
    // Tankbuster entry.
    public enum PredictedDamageType { None, Raidwide, Tankbuster, Shared, Invulnerability }

    public WPos PlayerPosition;
    public WPos Center;
    public ArenaBounds Bounds = new ArenaBoundsCircle(20f);

    /// <summary>
    /// Bounds the pathfinder searches, when they must differ from the arena's: slightly larger for a fight that
    /// wants you pressed against the wall. Defaults to <see cref="Bounds"/>.
    /// </summary>
    public ArenaBounds? PathfindMapBounds;

    /// <summary>
    /// A wider floor for when nothing on <see cref="Bounds"/> is clear: the floor less half the margin kept off a
    /// barrier that kills (<see cref="ModuleBase.BarrierMargin"/>). Null for a floor with no margin.
    /// </summary>
    public ArenaBounds? SpareBounds;

    public readonly List<ForbiddenZone> ForbiddenZones = [];
    public readonly List<Enemy> PotentialTargets = [];
    public List<ShapeDistance> TemporaryObstacles = [];
    public readonly List<Func<WPos, float>> GoalZones = [];
    public readonly List<(Angle center, Angle halfWidth, DateTime activation)> ForbiddenDirections = [];
    public readonly List<(BitMask players, DateTime activation, PredictedDamageType type, uint action)> PredictedDamage = [];

    /// <summary>
    /// Instance ID of the tank who should drop aggro so another tank provokes; 0 when no swap is called for.
    /// </summary>
    public ulong TankSwapCurrentTank;

    /// <summary>When the swap must be done by; <c>default</c> when unknown.</summary>
    public DateTime TankSwapBy;
    public readonly List<(SpecialMode mode, DateTime activation, DateTime finish)> SpecialModes = [];
    public readonly ActionQueue ActionsToExecute = new();

    // InteractWithTarget is published as Minerva.Hints.InteractTarget for the rotation plugin to click;
    // InteractWithOID is not.

    /// <summary>An interactable this fight requires (a lever, an aetheryte), by OID.</summary>
    public uint InteractWithOID;

    /// <summary>Which actor to interact with, once one matching <see cref="InteractWithOID"/> is found.</summary>
    public Actor? InteractWithTarget;

    /// <summary>
    /// Ways across the arena that the floor does not connect (M08S's wolf platforms). Collected, not routed through.
    /// </summary>
    public readonly List<Pathfinding.Teleporter> Teleporters = [];

    /// <summary>Force the player's target, for fights that demand a specific one.</summary>
    public Actor? ForcedTarget;

    /// <summary>Force movement in a direction regardless of the pathfinder.</summary>
    public WDir ForcedMovement;

    /// <summary>Where a module would like the boss dragged to. Recorded only.</summary>
    public WPos? DesiredTargetLocation;

    /// <summary>Statuses the fight wants cancelled, each with the source that applied it.</summary>
    public readonly List<(uint StatusId, ulong SourceId)> StatusesToCancel = [];

    /// <summary>A cleansable debuff is out and someone should Esuna it.</summary>
    public BitMask ShouldCleanse;

    /// <summary>The mechanic wants a jump (knockback-immunity windows, some platform fights).</summary>
    public bool WantJump;

    /// <summary>The fight is starting and the player is still mounted.</summary>
    public bool WantDismount;

    /// <summary>
    /// Reach of the role-play kit being played (<see cref="QuestBattle.UnmanagedRotation"/>), 0 when none: Hien 3
    /// yalms, Y'shtola 25. The kit, not the job underneath, then says whether uptime is melee.
    /// </summary>
    public float RoleplayKitRange;

    /// <summary>
    /// A quest battle script is running this solo duty (<see cref="QuestBattle.QuestBattle"/>), so the character
    /// goes to things rather than only dodging them.
    /// </summary>
    public bool QuestDriven;

    /// <summary>The walk a quest battle script still has ahead, in order, with heights; null when it wants none.</summary>
    public IReadOnlyList<Vector3>? QuestTravel;

    /// <summary>How far a dodge may land from the cheapest safe spot, in yalms, so characters standing together do not
    /// all walk to the same cell; 0 is off. <see cref="LandingSeed"/> says whose taste it is.</summary>
    public float LandingSpread;

    public ulong LandingSeed;

    public void Clear()
    {
        this.RoleplayKitRange = 0f;
        this.QuestDriven = false;
        this.QuestTravel = null;
        this.LandingSpread = 0f;
        this.LandingSeed = 0ul;
        this.touchZones = [];
        this.touchTables[0].Valid = this.touchTables[1].Valid = false;
        this.ForbiddenZones.Clear();
        this.PotentialTargets.Clear();
        this.TemporaryObstacles = [];
        this.WalkableGround = null;
        this.WalkableMesh = null;
        this.SpareBounds = null;
        this.PositioningZones.Clear();
        this.PositioningSuspended = false;
        this.HoldPositioningLate = false;
        this.WalkBackAroundLiveGround = false;
        this.UptimeHeld = false;
        this.TankCooldownsOnCall = false;
        this.GoalZones.Clear();
        this.ForbiddenDirections.Clear();
        this.PredictedDamage.Clear();
        this.TankSwapCurrentTank = 0uL;
        this.TankSwapBy = default;
        this.SpecialModes.Clear();
        this.ActionsToExecute.Clear();
        this.PathfindMapBounds = null;
        this.Teleporters.Clear();
        this.StatusesToCancel.Clear();
        this.InteractWithOID = 0;
        this.InteractWithTarget = null;
        this.ForcedTarget = null;
        this.ForcedMovement = default;
        this.DesiredTargetLocation = null;
        this.ShouldCleanse.Reset();
        this.WantJump = false;
        this.WantDismount = false;
    }

    // The arenaProjectionLayer pair is not read: the component that raised the zone already judged it against the
    // viewer's floor. Kept so BossmodReborn modules port unchanged.
    public void AddForbiddenZone(ShapeDistance shapeDistance, DateTime activation = default, ulong source = default,
        int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
        => this.AddZone(new ForbiddenZone(shapeDistance, activation, source));

    public void AddForbiddenZone(AOEShape shape, WPos origin, Angle rotation = default, DateTime activation = default, ulong source = default,
        int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
        => this.AddZone(new ForbiddenZone(shape.Distance(origin, rotation), activation, source));

    /// <summary>
    /// An AOE as forbidden ground. Its own distance wins over its shape: that is how a module says "stand inside
    /// this" (Ogbunabali's sand).
    /// </summary>
    public void AddForbiddenZone(in AOEInstance aoe)
        => this.AddZone(new ForbiddenZone(aoe.ShapeDistance ?? aoe.Shape.Distance(aoe.Origin, aoe.Rotation), aoe.Activation));

    private void AddZone(in ForbiddenZone zone)
    {
        this.ForbiddenZones.Add(zone);
        if (zone.Activation == DateTime.MaxValue && IsUnbounded(zone.ShapeDistance))
            this.PositioningZones.Add(zone.ShapeDistance);
    }

    /// <summary>
    /// "Stand here" instructions: unbounded zones added at <see cref="DateTime.MaxValue"/>, BossmodReborn's way of
    /// saying "go to this spot". Damage tests skip them; only the dodge's choice of where to stand reads them,
    /// through <see cref="Misplaced"/>. A bounded zone at MaxValue means "never" and is not one.
    /// </summary>
    public readonly List<ShapeDistance> PositioningZones = [];

    /// <summary>
    /// Set by the solver for its last-resort pass: a spot to stand on is never worth a hit.
    /// </summary>
    public bool PositioningSuspended;

    /// <summary>
    /// Hold the positioning spot until the last moment that still leaves time to get out. Per frame. Chewchum's
    /// bomb is pushed from inside Sand Breath.
    /// </summary>
    public bool HoldPositioningLate;

    /// <summary>
    /// The walk back to uptime goes round ground that is already live instead of waiting behind it (Loosefrox's
    /// quicksand pits). Per frame. Opt-in: on Borgny's poison trails it costs more hits from the cone.
    /// </summary>
    public bool WalkBackAroundLiveGround;

    /// <summary>
    /// Dodge, but make no walk for uptime: chasing the target is pointless (Accept No Imitators' Hellward Bound
    /// dashes corner to corner). Per frame.
    /// </summary>
    public bool UptimeHeld;

    /// <summary>
    /// The fight calls the tank's long cooldowns itself, so a rotation should not spend them unasked (the Final
    /// Verse (Quantum)). Published as Minerva.Hints.TankCooldownsOnCall.
    /// </summary>
    public bool TankCooldownsOnCall;

    /// <summary>
    /// Is this point outside ground a positioning instruction assigns? No safety margin: a one-yalm landing spot
    /// (Diamond Dust slides) would have no point left inside it.
    /// </summary>
    public bool Misplaced(WPos p)
    {
        if (this.PositioningSuspended)
            return false;
        for (var i = 0; i < this.PositioningZones.Count; ++i)
            if (this.PositioningZones[i].Distance(p) <= 0f)
                return true;
        return false;
    }

    /// <summary>
    /// Does this shape forbid ground without end? Asked of eight points a hundred kilometres out, where no AOE reaches.
    /// </summary>
    private static bool IsUnbounded(ShapeDistance shape)
    {
        const float far = 100000f;
        for (var i = 0; i < 8; ++i)
            if (shape.Distance(new WPos(0f, 0f) + (new Angle(i * (Angle.TwoPI / 8f)).ToDirection() * far)) <= 0f)
                return true;
        return false;
    }

    public Enemy? FindEnemy(Actor? actor)
    {
        if (actor == null)
            return null;
        for (var i = 0; i < this.PotentialTargets.Count; ++i)
            if (this.PotentialTargets[i].Actor == actor)
                return this.PotentialTargets[i];
        return null;
    }

    public void SetPriority(Actor? actor, int priority)
    {
        if (this.FindEnemy(actor) is { } e)
            e.Priority = priority;
    }

    public void PrioritizeTargetsByOID(uint oid, int priority = 0)
    {
        foreach (var e in this.PotentialTargets)
            if (e.Actor.OID == oid)
                e.Priority = priority;
    }

    public void PrioritizeTargetsByOID(uint[] oids, int priority = 0)
    {
        foreach (var e in this.PotentialTargets)
            if (Array.IndexOf(oids, e.Actor.OID) >= 0)
                e.Priority = priority;
    }

    public void PrioritizeTargetsByOIDAndForbidDOTs(uint oid, int priority = 0, bool forbidDots = false)
    {
        foreach (var e in this.PotentialTargets)
        {
            if (e.Actor.OID == oid)
            {
                e.Priority = priority;
                e.ForbidDOTs = forbidDots;
            }
        }
    }

    /// <summary>Brings enemies held back as not yet fighting up to 0, so the AI pulls them. Forbidden and invincible
    /// ones stay.</summary>
    public void PrioritizeAll()
    {
        foreach (var e in this.PotentialTargets)
            if (e.Priority < 0 && e.Priority > Enemy.PriorityInvincible)
                e.Priority = 0;
    }

    /// <summary>Click the first targetable actor of <paramref name="oid"/>, if any. BossmodReborn calls this
    /// <c>InteractWithOID</c>, which here is a field.</summary>
    public void InteractWith(WorldState ws, uint oid)
    {
        this.InteractWithOID = oid;
        this.InteractWithTarget = null;
        foreach (var a in ws.Actors)
        {
            if (a.OID == oid && a.IsTargetable && !a.IsDestroyed)
            {
                this.InteractWithTarget = a;
                return;
            }
        }
    }

    public void InteractWith<OID>(WorldState ws, OID oid) where OID : Enum => this.InteractWith(ws, (uint)(object)oid);

    /// <summary>The enemies at the top priority (0 at least), as BossmodReborn's <c>PriorityTargetsSpan</c>.</summary>
    public List<Enemy> PriorityTargets()
    {
        var top = 0;
        foreach (var e in this.PotentialTargets)
            if (!e.Actor.IsDeadOrDestroyed)
                top = Math.Max(top, e.Priority);
        var result = new List<Enemy>();
        foreach (var e in this.PotentialTargets)
            if (e.Priority == top && !e.Actor.IsDeadOrDestroyed)
                result.Add(e);
        return result;
    }

    /// <summary>How many top-priority enemies a circle here would hit; 0 if it would hit a forbidden one.</summary>
    public int NumPriorityTargetsInAOECircle(WPos origin, float radius)
    {
        foreach (var e in this.PotentialTargets)
            if (e.Priority == Enemy.PriorityForbidden && e.Actor.Position.InCircle(origin, radius + e.Actor.HitboxRadius))
                return 0;
        var count = 0;
        foreach (var e in this.PriorityTargets())
            if (e.Actor.Position.InCircle(origin, radius + e.Actor.HitboxRadius))
                ++count;
        return count;
    }

    /// <summary>A goal that scores each point by how many top-priority enemies an AOE circle there would catch.</summary>
    public Func<WPos, float> GoalAOECircle(float radius)
    {
        var targets = this.PriorityTargets().ConvertAll(e => (pos: e.Actor.Position, radius: e.Actor.HitboxRadius));
        return p =>
        {
            var n = 0;
            foreach (var t in targets)
                if (t.pos.InCircle(p, radius + t.radius))
                    ++n;
            return n;
        };
    }

    /// <summary>The AOE goal where it catches at least <paramref name="minAOETargets"/>; else the single-target goal.</summary>
    public static Func<WPos, float> GoalCombined(Func<WPos, float> singleTarget, Func<WPos, float> aoe, int minAOETargets)
    {
        if (minAOETargets >= 50)
            return singleTarget; // an AOE never pays, so do not bother
        return p =>
        {
            var extra = aoe(p) - minAOETargets;
            return extra >= 0 ? 3f + extra : singleTarget(p);
        };
    }

    public void AddSpecialMode(SpecialMode mode, DateTime activation, DateTime finish = default)
        => this.SpecialModes.Add((mode, activation, finish));
    /// <summary>The special mode active at <paramref name="now"/>. A default finish means "until cleared".</summary>
    public SpecialMode ActiveSpecialMode(DateTime now)
    {
        foreach (var (mode, activation, finish) in this.SpecialModes)
            if (activation <= now && (finish == default || finish > now))
                return mode;
        return SpecialMode.Normal;
    }

    /// <summary>True while any player action would punish (Pyretic). Rotation plugins read it over IPC to hard-pause.</summary>
    public bool MustNotAct(DateTime now) => this.ActiveSpecialMode(now) == SpecialMode.Pyretic;

    /// <summary>True while movement would punish (Pyretic-style, or a movement-only stand-still mechanic).</summary>
    public bool MustNotMove(DateTime now) => this.ActiveSpecialMode(now) is SpecialMode.Pyretic or SpecialMode.NoMovement;

    /// <summary>True while standing still would punish (Shinryu's Paradox hands out both icons at once).</summary>
    public bool MustKeepMoving(DateTime now) => this.ActiveSpecialMode(now) == SpecialMode.Freezing;

    /// <summary>When the next window that punishes acting begins, or null if none is known.</summary>
    public DateTime? NextMustNotAct(DateTime now) => this.NextMode(now, static m => m == SpecialMode.Pyretic);

    /// <summary>When the next window that punishes movement begins, or null if none is known.</summary>
    public DateTime? NextMustNotMove(DateTime now) => this.NextMode(now, static m => m is SpecialMode.Pyretic or SpecialMode.NoMovement);

    private DateTime? NextMode(DateTime now, Func<SpecialMode, bool> match)
    {
        DateTime? soonest = null;
        foreach (var (mode, activation, finish) in this.SpecialModes)
        {
            if (!match(mode) || (finish != default && finish <= now))
                continue;
            var at = activation < now ? now : activation; // already inside it: it begins now
            if (soonest is not { } s || at < s)
                soonest = at;
        }

        return soonest;
    }

    /// <summary>
    /// Seconds the player can stand here and cast before something forces a move, the walk out already taken off.
    /// <see cref="float.MaxValue"/> when nothing pending touches this spot. Same meaning and units as
    /// BossmodReborn's <c>Hints.MaxCastTime</c>.
    /// </summary>
    public float MaxCastTime(DateTime now, float margin = 0f, float moveSpeed = 6f)
    {
        var budget = float.MaxValue;

        // a stand-still punisher ends the cast outright, whatever the ground is doing
        if (this.MustNotAct(now))
            return 0f;
        if (this.NextMustNotAct(now) is { } noAct)
            budget = MathF.Max((float)(noAct - now).TotalSeconds, 0f);

        foreach (var z in this.ForbiddenZones)
        {
            var walk = EscapeDistance(z.ShapeDistance, this.PlayerPosition, margin);
            if (walk <= 0f)
                continue;                                       // this one never asks us to move

            var lands = MathF.Max((float)(z.Activation - now).TotalSeconds, 0f);
            budget = MathF.Min(budget, MathF.Max(lands - (walk / MathF.Max(moveSpeed, 0.01f)), 0f));
        }

        return budget;
    }

    /// <summary>How far out of a zone the player has to walk to be clear of it by <paramref name="margin"/>. A shape
    /// that reports no depth (<see cref="SDShapeCheck"/>) is searched in rings outward.</summary>
    private static float EscapeDistance(ShapeDistance z, WPos p, float margin)
    {
        if (z is not (SDShapeCheck or SDYesNo))
        {
            var d = z.Distance(p);
            return d > margin ? 0f : MathF.Max(margin - d, 0f);
        }

        if (!z.Contains(p) && margin <= 0f)
            return 0f;

        const float step = 1f;
        const float maxSearch = 30f;
        for (var r = z.Contains(p) ? step : margin; r <= maxSearch; r += step)
        {
            // one clear bearing is an escape
            for (var i = 0; i < 8; ++i)
            {
                var a = (i * 45f).Degrees();
                if (!z.Contains(p + (a.ToDirection() * r)))
                    return r;
            }
        }

        return maxSearch; // hemmed in: charge the full search rather than pretend it is free
    }

    /// <summary>When the soonest gaze snapshots facing, or null if none is pending.</summary>
    public DateTime? NextGazeResolve(DateTime now)
    {
        DateTime? soonest = null;
        foreach (var (_, _, activation) in this.ForbiddenDirections)
        {
            var at = activation == default || activation < now ? now : activation;
            if (soonest is not { } s || at < s)
                soonest = at;
        }

        return soonest;
    }

    /// <summary>BossmodReborn's name for <see cref="PotentialTargets"/>.</summary>
    public List<Enemy> Enemies => this.PotentialTargets;

    /// <summary>
    /// A goal zone pulling the party toward where <paramref name="target"/> has to be dragged. Zero everywhere when
    /// the target is already close enough, or was never declared a target.
    /// </summary>
    public Func<WPos, float> PullTargetToLocation(Actor target, WPos destination, float destRadius = 2f)
    {
        var enemy = this.FindEnemy(target);
        if (enemy == null)
            return static _ => 0f;

        var adjRange = enemy.TankDistance + target.HitboxRadius + 0.5f;
        var desiredToTarget = target.Position - destination;
        if (desiredToTarget.LengthSq() <= destRadius * destRadius)
            return static _ => 0f;

        var dest = destination - adjRange * desiredToTarget.Normalized();
        return GoalSingleTarget(dest, 1f, 10f);
    }

    /// <param name="action">The cast that announces the damage, or the hit itself when there is none; 0 when unknown.</param>
    public void AddPredictedDamage(BitMask players, DateTime activation, PredictedDamageType type = PredictedDamageType.Raidwide, uint action = 0)
        => this.PredictedDamage.Add((players, activation, type, action));

    public static Func<WPos, float> GoalSingleTarget(WPos target, float radius, float weight = 1f)
        => p => p.InCircle(target, radius) ? weight : 0f;
    public static Func<WPos, float> GoalSingleTarget(Actor target, float range, float weight = 1f)
        => GoalSingleTarget(target.Position, range + target.HitboxRadius, weight);

    /// <summary>Full weight anywhere inside the ring — "stand in the donut, anywhere".</summary>
    public static Func<WPos, float> GoalDonut(WPos center, float innerRadius, float outerRadius, float weight = 1f)
        => p => p.InDonut(center, innerRadius, outerRadius) ? weight : 0f;

    /// <summary>Full weight anywhere inside the rectangle.</summary>
    public static Func<WPos, float> GoalRectangle(WPos center, WDir direction, float halfWidth, float halfHeight, float weight = 1f)
        => p => p.InRect(center, direction, halfHeight, halfHeight, halfWidth) ? weight : 0f;

    /// <summary>
    /// A graded pull toward a point: full weight on it, fading to nothing at <paramref name="maxDistance"/>, so a
    /// solve that cannot reach the spot still moves toward it.
    /// </summary>
    public static Func<WPos, float> GoalProximity(WPos destination, float maxDistance, float maxWeight)
    {
        var invDistSq = 1f / MathF.Max(maxDistance * maxDistance, 1e-4f);
        return p => maxWeight * (1f - Math.Clamp(invDistSq * (p - destination).LengthSq(), 0f, 1f));
    }

    public static Func<WPos, float> GoalProximity(Actor target, float range, float weight = 1f)
        => GoalProximity(target.Position, range + target.HitboxRadius, weight);

    /// <summary>Combined attractor weight of a point across all goal zones (higher = more desirable).</summary>
    public float GoalScore(WPos p)
    {
        var score = 0f;
        for (var i = 0; i < this.GoalZones.Count; ++i)
            score += this.GoalZones[i](p);
        return score;
    }

    /// <summary>
    /// How far past a gaze's edge a turn aims: the rotation turns the character back toward its target on every
    /// action, and the turn itself takes several frames.
    /// </summary>
    public static readonly Angle GazeFacingMargin = 25f.Degrees();

    /// <summary>A facing clear of every gaze arc resolving by <paramref name="deadline"/>. False when none is.</summary>
    public bool TryFindSafeFacing(DateTime deadline, Angle preferred, out Angle facing)
        => !this.TryFindBestFacing(deadline, preferred, out facing, out var hit) || hit == 0;

    /// <summary>
    /// The facing hit by the fewest gazes, and how many that is: one gaze instead of three is worth turning for.
    /// False when nothing constrains facing.
    /// </summary>
    public bool TryFindBestFacing(DateTime deadline, Angle preferred, out Angle facing, out int gazesHit)
    {
        facing = preferred;
        gazesHit = 0;

        var active = new List<(Angle Center, Angle HalfWidth)>();
        foreach (var (center, halfWidth, activation) in this.ForbiddenDirections)
            if (activation == default || activation <= deadline)
                active.Add((center, halfWidth));

        if (active.Count == 0)
            return false;

        gazesHit = Hits(preferred, active);
        // A facing only just clear of an arc is still improved: the rotation auto-faces the target and the dodge
        // walks the character while the eye moves (Phantom Hydra's five-second gaze).

        // Candidates: each arc's edges pushed out by the margin, and the heading opposite it. Coverage only changes
        // at an edge, so the fewest-hit heading is one of these or the current one.
        var bestHits = gazesHit;
        var bestTurn = 0f;      // the incumbent is the current facing, which is no turn at all
        var bestClear = Clearance(preferred, active);
        var best = preferred;   // a local, because an out parameter cannot be touched from a local function
        foreach (var (center, halfWidth) in active)
        {
            for (var side = -1; side <= 1; side += 2)
                Consider(new Angle(center.Rad + (side * (halfWidth.Rad + GazeFacingMargin.Rad))));
            Consider(center + 180f.Degrees());
        }

        facing = best;
        gazesHit = bestHits;
        return true;

        void Consider(Angle candidate)
        {
            var hits = Hits(candidate, active);
            var turn = MathF.Abs((candidate - preferred).Normalized().Rad);
            var clear = Clearance(candidate, active);

            // Fewer gazes wins; then clearance, capped at the margin; then the shorter turn.
            var cappedClear = MathF.Min(clear, GazeFacingMargin.Rad);
            var cappedBest = MathF.Min(bestClear, GazeFacingMargin.Rad);
            var better = hits < bestHits
                || (hits == bestHits && cappedClear > cappedBest + 0.001f)
                || (hits == bestHits && MathF.Abs(cappedClear - cappedBest) <= 0.001f && turn < bestTurn);
            if (!better)
                return;
            best = candidate;
            bestHits = hits;
            bestTurn = turn;
            bestClear = clear;
        }

        static int Hits(Angle a, List<(Angle Center, Angle HalfWidth)> arcs)
        {
            var n = 0;
            foreach (var (center, halfWidth) in arcs)
                if (MathF.Abs((a - center).Normalized().Rad) <= halfWidth.Rad)
                    ++n;
            return n;
        }

        // How far this heading is from the nearest arc it is NOT inside; negative while inside one.
        static float Clearance(Angle a, List<(Angle Center, Angle HalfWidth)> arcs)
        {
            var worst = float.MaxValue;
            foreach (var (center, halfWidth) in arcs)
                worst = MathF.Min(worst, MathF.Abs((a - center).Normalized().Rad) - halfWidth.Rad);
            return worst == float.MaxValue ? MathF.PI : worst;
        }
    }

    /// <summary>
    /// Is <paramref name="to"/> inside the arena and clear of every forbidden zone and obstacle? Not time-aware, as
    /// BossmodReborn's <c>IsPositionSafe</c>; for "safe for the next N seconds" use <see cref="MaxCastTime"/>.
    /// </summary>
    public bool IsPositionSafe(WPos to)
    {
        if (this.Bounds != null && !this.Bounds.Contains(this.Center, to))
            return false;
        if (this.InObstacle(to))
            return false;
        foreach (var z in this.ForbiddenZones)
            if (z.Contains(to))
                return false;
        return true;
    }

    /// <summary>
    /// Is a dash safe? The destination has to be safe, and on custom bounds the straight line must not leave the
    /// floor on the way (a dash across the mouth of a horseshoe).
    /// </summary>
    public bool IsDashSafe(WPos from, WPos to)
    {
        if (!this.IsPositionSafe(to))
            return false;

        if (from != to && this.Bounds is ArenaBoundsCustom)
        {
            var delta = to - from;
            var len = delta.Length();
            if (len > 0f)
            {
                var wall = this.Bounds.IntersectRay(this.Center, from, delta / len);
                if (wall >= 0f && wall < len)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// When set, ground nobody has stood on is an obstacle. Only for content with no module, where the arena is a
    /// rectangle guessed round where the party has been.
    /// </summary>
    public KnownGround? WalkableGround;

    /// <summary>
    /// Ground the navmesh says is reachable from the player, counted as known ground beside
    /// <see cref="WalkableGround"/>. Only where the arena is a guess and the mesh is trusted (<see cref="MeshGround.UsedIn"/>).
    /// </summary>
    public MeshGround? WalkableMesh;

    /// <summary>True if a point sits inside a standing obstacle (always dangerous, no activation time).</summary>
    public bool InObstacle(WPos p)
    {
        if (this.WalkableGround is { } ground && !ground.Near(p) && this.WalkableMesh?.Contains(p) != true)
            return true;
        for (var i = 0; i < this.TemporaryObstacles.Count; ++i)
            if (this.TemporaryObstacles[i].Contains(p))
                return true;
        return false;
    }

    /// <summary>Is a point inside any zone that resolves at or before <paramref name="deadline"/> (or any standing obstacle)?</summary>
    public bool InImminentDanger(WPos p, DateTime deadline)
    {
        if (this.InObstacle(p))
            return true;
        foreach (var z in this.ForbiddenZones)
            if (z.Activation <= deadline && z.Contains(p))
                return true;
        return false;
    }

    /// <summary>
    /// Seconds until this spot becomes lethal: zero when it already is, <see cref="float.MaxValue"/> when nothing
    /// is coming.
    /// </summary>
    public float SecondsUntilDangerAt(WPos p, DateTime now, float margin)
        => this.SecondsUntilDangerAt(p, now, margin, null);

    /// <param name="leaving">Where the walk starts: zones already covering it are skipped.</param>
    /// <param name="leavingMargin">How close to a zone <paramref name="leaving"/> must be to count as leaving it;
    /// the safety margin when null.</param>
    /// <param name="pendingStartCounts">Skip only those of them that have already fired.</param>
    public float SecondsUntilDangerAt(WPos p, DateTime now, float margin, WPos? leaving, float? leavingMargin = null, bool pendingStartCounts = false)
    {
        if (this.InObstacle(p))
            return 0f;
        var soonest = float.MaxValue;
        foreach (var z in this.ForbiddenZones)
        {
            // a stand-here instruction is never danger (see ZoneTouches)
            if (z.Activation == DateTime.MaxValue || !Touches(z, p, margin))
                continue;
            var seconds = z.Activation == default ? 0f : (float)(z.Activation - now).TotalSeconds;
            if (leaving is { } start && (!pendingStartCounts || seconds <= 0f) && Touches(z, start, leavingMargin ?? margin))
                continue;
            soonest = MathF.Min(soonest, MathF.Max(seconds, 0f));
        }

        return soonest;
    }

    /// <summary>
    /// Does this zone cover the point, allowing for the safety margin? Less-or-equal, so that at margin 0 it agrees
    /// with Contains: a cell exactly on an AOE's edge is inside it.
    /// </summary>
    internal static bool Touches(in ForbiddenZone z, WPos at, float margin)
    {
        if (z.Beyond(at, margin))
            return false;
        // a yes/no answer has no distance to hold a margin against: only the inside counts (see SDYesNo)
        if (z.ShapeDistance is SDYesNo)
            return z.ShapeDistance.Distance(at) <= 0f;
        if (z.ShapeDistance is not SDShapeCheck)
            return z.ShapeDistance.Distance(at) <= margin;
        if (z.Contains(at))
            return true;
        if (margin <= 0f)
            return false;
        for (var i = 0; i < 8; ++i)
            if (z.Contains(at + (new Angle(i * (Angle.TwoPI / 8f)).ToDirection() * margin)))
                return true;
        return false;
    }

    /// <summary>
    /// Would every step of the walk still be safe by the time the character got there? A zone already covering the
    /// start does not count: it is the reason for the walk.
    /// </summary>
    /// <param name="leavingMargin">0 holds a walk that starts beside a zone, but outside it, to that zone.</param>
    /// <param name="pendingStartCounts">Unless it has yet to fire: for a walk planned elsewhere, as before a push.</param>
    public bool WalkIsClear(WPos from, WPos to, DateTime now, float margin, float moveSpeed, float? leavingMargin = null, bool pendingStartCounts = false)
    {
        if (moveSpeed <= 0f)
            return true;
        var delta = to - from;
        var distance = delta.Length();
        if (distance < 0.01f)
            return true;
        var step = delta / distance;
        var samples = Math.Clamp((int)MathF.Ceiling(distance / 2f), 1, 16);
        for (var i = 1; i <= samples; ++i)
        {
            var along = distance * i / samples;
            if (this.SecondsUntilDangerAt(from + (step * along), now, margin, from, leavingMargin, pendingStartCounts) <= (along / moveSpeed) + 0.3f)
                return false;
        }

        return true;
    }

    /// <summary>
    /// How far this point sits from the nearest thing that will hurt it, in yalms, capped at <paramref name="cap"/>;
    /// zero inside danger. Tells a roomy spot from the narrow end of a wedge that only just passes the margin
    /// (Accept No Imitators' cones). Zones that cannot measure a distance are skipped.
    /// </summary>
    public float ClearanceAt(WPos p, DateTime deadline, float cap)
    {
        var room = cap;
        foreach (var z in this.ForbiddenZones)
        {
            if (z.Activation > deadline || z.ShapeDistance is SDShapeCheck or SDYesNo || z.Beyond(p, room))
                continue;
            var d = z.ShapeDistance.Distance(p);
            if (d < room)
            {
                if (d <= 0f)
                    return 0f;
                room = d;
            }
        }

        return room;
    }

    /// <summary>
    /// Every targetable, hostile, live enemy: priority 0 while in combat, <see cref="Enemy.PriorityUndesirable"/>
    /// while not, so nothing reads as "go and pull that". With <paramref name="ours"/>, in combat means its target
    /// is one of ours; trash passes it, since out in the open everything is in combat with someone.
    /// </summary>
    public void SeedPotentialTargets(IEnumerable<Actor> actors, Func<ulong, bool>? ours = null)
    {
        foreach (var a in actors)
        {
            if (a.Type is not (ActorType.Enemy or ActorType.Part) || a.IsAlly || a.IsDeadOrDestroyed || !a.IsTargetable)
                continue;
            var engaged = a.InCombat && (ours == null || ours(a.TargetID));
            this.PotentialTargets.Add(new Enemy(a, engaged ? 0 : Enemy.PriorityUndesirable));
        }
    }

    /// <summary>
    /// With nothing ranked above the default, raises every engaged enemy from 0 to 1: only ranked enemies are
    /// walked to once the primary is dead (Younger Tablitaur's Elder).
    /// </summary>
    public void RankSurvivors()
    {
        foreach (var e in this.PotentialTargets)
            if (e.Priority > 0)
                return;
        foreach (var e in this.PotentialTargets)
            if (e.Priority == 0)
                e.Priority = 1;
    }

    /// <summary>The module says not to attack this one (invincible, or forbidden outright): no uptime to regain on it.</summary>
    public bool IsForbiddenTarget(Actor a)
    {
        // An untargetable actor is never seeded: Shinryu's body stays the primary actor ~53s after going untargetable.
        if (!a.IsTargetable)
            return true;
        foreach (var e in this.PotentialTargets)
            if (e.Actor == a)
                return e.Priority <= Enemy.PriorityInvincible;
        return false;
    }

    /// <summary>
    /// Enemy statuses that mean "cannot be damaged". Not 1570, the player-side cutscene invincibility, nor
    /// directional wards (1125), which are left to modules.
    /// </summary>
    private static readonly uint[] InvincibleStatusIds = [325, 775, 671, 4410, 4875];

    /// <summary>
    /// Marks every potential target that is invincible by status, or no longer targetable, as
    /// <see cref="Enemy.PriorityInvincible"/>. Call after the module has built its hints.
    /// </summary>
    public void MarkInvincibleByStatus()
    {
        foreach (var e in this.PotentialTargets)
        {
            if (e.Priority <= Enemy.PriorityInvincible)
                continue;
            if (!e.Actor.IsTargetable)
            {
                e.Priority = Enemy.PriorityInvincible;
                continue;
            }
            foreach (var sid in InvincibleStatusIds)
            {
                if (e.Actor.FindStatus(sid) != null)
                {
                    e.Priority = Enemy.PriorityInvincible;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Distances closer than this count as equal when choosing between targets, so the choice does not flip between
    /// two mobs standing together.
    /// </summary>
    public const float SameDistance = 3f;

    /// <summary>
    /// The enemy to be on: the nearest at the highest priority raised above the default. A tie goes to the
    /// character's own target, then to the previous choice. Null when nothing is raised.
    /// </summary>
    public Actor? BestPrioritisedTarget(WPos player, ulong currentTargetID, ulong previousChoiceID)
        => this.BestTarget(player, currentTargetID, previousChoiceID, 1);

    /// <summary>
    /// The same choice among everything already in the fight, whatever its priority: what to walk to in trash.
    /// Out-of-combat enemies are never candidates, so this cannot start a pull.
    /// </summary>
    public Actor? BestEngagedTarget(WPos player, ulong currentTargetID, ulong previousChoiceID)
        => this.BestTarget(player, currentTargetID, previousChoiceID, 0);

    private Actor? BestTarget(WPos player, ulong currentTargetID, ulong previousChoiceID, int floor)
    {
        var top = int.MinValue;
        foreach (var e in this.PotentialTargets)
            if (e.Priority > Enemy.PriorityInvincible && !e.Actor.IsDeadOrDestroyed)
                top = Math.Max(top, e.Priority);
        if (top < floor)
            return null;

        Actor? best = null;
        var bestDistance = float.MaxValue;
        var bestIsCurrent = false;
        var bestIsPrevious = false;
        foreach (var e in this.PotentialTargets)
        {
            if (e.Priority != top || e.Actor.IsDeadOrDestroyed)
                continue;
            var distance = MathF.Max(SameDistance, (e.Actor.Position - player).Length() - e.Actor.HitboxRadius);
            var isCurrent = e.Actor.InstanceID == currentTargetID;
            var isPrevious = e.Actor.InstanceID == previousChoiceID;
            var better = best == null
                || distance < bestDistance - 0.01f
                || (distance <= bestDistance + 0.01f && ((isCurrent && !bestIsCurrent) || (isCurrent == bestIsCurrent && isPrevious && !bestIsPrevious)));
            if (better)
            {
                best = e.Actor;
                bestDistance = distance;
                bestIsCurrent = isCurrent;
                bestIsPrevious = isPrevious;
            }
        }

        return best;
    }

    /// <summary>Also rejects a point within <paramref name="margin"/> of a danger zone.</summary>
    public bool InImminentDanger(WPos p, DateTime deadline, float margin)
    {
        if (this.InObstacle(p))
            return true;

        foreach (var z in this.ForbiddenZones)
            if (z.Activation <= deadline && Touches(z, p, margin))
                return true;

        return false;
    }

    /// <summary>One cell for the route grid: dangerous by the deadline, which zones make it so, and how long until
    /// anything at all covers it.</summary>
    public readonly record struct CellDanger(bool Risky, ulong Zones, float SecondsUntilDanger);

    /// <summary>
    /// A cell's danger in one pass over the zone list. Obstacles are not checked: the caller knows which cells are solid.
    /// </summary>
    public CellDanger DangerAt(WPos p, DateTime deadline, DateTime now, float margin)
    {
        var risky = false;
        var mask = 0ul;
        var soonest = float.MaxValue;
        var count = this.ForbiddenZones.Count;
        for (var k = 0; k < count; ++k)
        {
            var z = this.ForbiddenZones[k];
            // a stand-here instruction is never danger (see ZoneTouches)
            if (z.Activation == DateTime.MaxValue || !Touches(z, p, margin))
                continue;

            var seconds = z.Activation == default ? 0f : (float)(z.Activation - now).TotalSeconds;
            soonest = MathF.Min(soonest, MathF.Max(seconds, 0f));

            if (z.Activation <= deadline)
            {
                risky = true;
                mask |= 1ul << Math.Min(k, 63);
            }
        }

        return new CellDanger(risky, mask, soonest);
    }

    // Which zones touch each cell of the grids last asked about. Two, because a solve asks at its safety margin and
    // again at none.
    private sealed class TouchTable
    {
        public ulong[] Cells = [];
        public bool Valid;
        public WPos Origin;
        public float Cell;
        public float Margin;
        public int Width;
        public int Height;
    }

    private readonly TouchTable[] touchTables = [new(), new()];
    private int touchNewest;

    /// <summary>The route grids of the solve under way, shared by its attempts; null between solves.</summary>
    internal List<RouteGrid>? SolveGrids;

    // The zones the tables were built for. Clear resets it, or a frame with no zones would get last frame's answers.
    private ForbiddenZone[] touchZones = [];

    /// <summary>
    /// For every cell of a grid, one bit per forbidden zone touching it within <paramref name="margin"/>: measured
    /// once for all the grids a solve builds, one per deadline. Dropped by <see cref="Clear"/> every frame. Null
    /// with more than 64 zones; the caller measures directly then.
    /// </summary>
    internal ulong[]? ZoneTouches(WPos origin, float cell, int width, int height, float margin)
    {
        var zones = this.ForbiddenZones;
        if (zones.Count > 64)
            return null;
        if (!this.SameZonesAsTouches())
        {
            this.touchTables[0].Valid = this.touchTables[1].Valid = false;
            this.touchZones = [.. zones];
        }
        for (var t = 0; t < this.touchTables.Length; ++t)
        {
            var known = this.touchTables[t];
            if (known.Valid && known.Origin == origin && known.Cell == cell && known.Width == width && known.Height == height && known.Margin == margin)
            {
                this.touchNewest = t;
                return known.Cells;
            }
        }

        // the older of the two goes
        this.touchNewest = 1 - this.touchNewest;
        var table = this.touchTables[this.touchNewest];
        if (table.Cells.Length == width * height)
            Array.Clear(table.Cells);
        else
            table.Cells = new ulong[width * height];
        var cells = table.Cells;

        // Zone by zone, over only the cells its bounding circle reaches.
        for (var k = 0; k < zones.Count; ++k)
        {
            var zone = zones[k];
            // A stand-here instruction is never danger, and with no bounding circle it would be measured at every cell.
            if (zone.Activation == DateTime.MaxValue)
                continue;
            var bit = 1ul << k;
            zone.CellRange(origin, cell, width, height, margin, out var x0, out var x1, out var z0, out var z1);
            for (var z = z0; z <= z1; ++z)
            {
                for (var x = x0; x <= x1; ++x)
                {
                    // the same expression RouteGrid.Center uses, so the point measured is the point the grid means
                    var p = new WPos(origin.X + (x * cell), origin.Z + (z * cell));
                    if (Touches(zone, p, margin))
                        cells[(z * width) + x] |= bit;
                }
            }
        }

        table.Valid = true;
        table.Origin = origin;
        table.Cell = cell;
        table.Margin = margin;
        table.Width = width;
        table.Height = height;
        return cells;
    }

    private bool SameZonesAsTouches()
    {
        var zones = this.ForbiddenZones;
        if (this.touchZones.Length != zones.Count)
            return false;
        for (var k = 0; k < zones.Count; ++k)
        {
            var was = this.touchZones[k];
            var now = zones[k];
            if (!ReferenceEquals(was.ShapeDistance, now.ShapeDistance) || was.Activation != now.Activation || was.Source != now.Source)
                return false;
        }

        return true;
    }

    /// <summary><see cref="DangerAt"/> for a cell whose touching zones are already known (<see cref="ZoneTouches"/>).</summary>
    internal CellDanger DangerFromTouches(ulong touches, DateTime deadline, DateTime now)
    {
        var risky = false;
        var mask = 0ul;
        var soonest = float.MaxValue;
        while (touches != 0)
        {
            var k = System.Numerics.BitOperations.TrailingZeroCount(touches);
            touches &= touches - 1;
            var z = this.ForbiddenZones[k];

            var seconds = z.Activation == default ? 0f : (float)(z.Activation - now).TotalSeconds;
            soonest = MathF.Min(soonest, MathF.Max(seconds, 0f));

            if (z.Activation <= deadline)
            {
                risky = true;
                mask |= 1ul << k;
            }
        }

        return new CellDanger(risky, mask, soonest);
    }

    /// <summary>
    /// Which forbidden zones make this point imminent danger: one bit per zone, by its index in
    /// <see cref="ForbiddenZones"/>. Zones past the 64th share the last bit; obstacles are not included.
    /// </summary>
    public ulong ImminentZonesAt(WPos p, DateTime deadline, float margin)
    {
        var mask = 0ul;
        for (var k = 0; k < this.ForbiddenZones.Count; ++k)
        {
            var z = this.ForbiddenZones[k];
            if (z.Activation <= deadline && Touches(z, p, margin))
                mask |= 1ul << Math.Min(k, 63);
        }

        return mask;
    }
}

/// <summary>
/// A stand-in for BossmodReborn's action queue so ported components compile. Recorded only: Minerva presses nothing.
/// </summary>
public sealed class ActionQueue
{
    public static class Priority
    {
        public const float Minimal = 0f, Low = 1000f, Medium = 2000f, High = 3000f, VeryHigh = 4000f;

        // BossmodReborn's manual tiers, for modules that say "press this now" (an immunity before a knockback).
        public const float ManualOGCD = 4001f, ManualGCD = 4999f, ManualEmergency = 9000f;
    }

    public readonly List<(ActionID action, Actor? target, float priority, float castTime, Vector3 targetPos, Angle? facingAngle)> Entries = [];

    /// <summary>
    /// Record an action the fight wants pressed; <paramref name="targetPos"/> is for ground-targeted ones. Name the
    /// arguments past priority: BossmodReborn's Push has <c>expire</c> and <c>delay</c> before castTime.
    /// </summary>
    public void Push(ActionID action, Actor? target, float priority, float castTime = default, Vector3 targetPos = default, Angle? facingAngle = null)
        => this.Entries.Add((action, target, priority, castTime, targetPos, facingAngle));

    public void Clear() => this.Entries.Clear();
}
