namespace Minerva;

/// <summary>A danger area the AI should keep out of, resolving at <see cref="Activation"/>. Backed by a
/// <see cref="ShapeDistance"/> so any shape (analytic or boolean) and any boolean combination works.</summary>
public readonly struct ForbiddenZone
{
    public readonly ShapeDistance ShapeDistance;
    public readonly DateTime Activation;
    public readonly ulong Source;

    // The shape's bounding circle (ShapeDistance.Bounds), asked once here rather than per point; an infinite radius when
    // it has none, so nothing is ever beyond it.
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

    /// <summary>Is the point certainly further than <paramref name="reach"/> from everything this zone forbids? Only from
    /// its bounding circle, so false says nothing. A hundredth of a yalm of slack leaves the exact boundary to the shape.</summary>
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
/// Per-frame decision input for the auto-dodge engine: where the player is, the arena, and the
/// danger zones the active module's components contributed. Rebuilt each frame (see
/// <see cref="Clear"/>) and consumed by <see cref="ArenaPathfinder"/>. Game-free and testable.
/// The enemy-targeting / goal-zone / predicted-damage / special-mode members mirror BossmodReborn's
/// AIHints (BSD-3; see THIRD-PARTY-NOTICES.txt) so ported modules compile; Minerva is avoidance-only,
/// so its pathfinder consumes <see cref="ForbiddenZones"/> and <see cref="Bounds"/> — the rest are
/// recorded for modules/future use but do not yet drive movement.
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

        // Tank-AI intent, carried for source compatibility with ported modules. Minerva does not drive a
        // tank — it dodges for whoever is playing — so nothing reads these; a module setting DesiredPosition
        // is saying where this add ought to be dragged, which is real information a future tank mode wants.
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

    // Invulnerability: a hit the players in the mask can only live through with an invulnerability (a wild charge's
    // front toon). Announced beside its Tankbuster entry, which keeps ordinary mitigation timing.
    public enum PredictedDamageType { None, Raidwide, Tankbuster, Shared, Invulnerability }

    public WPos PlayerPosition;
    public WPos Center;
    public ArenaBounds Bounds = new ArenaBoundsCircle(20f);

    /// <summary>
    /// Bounds the pathfinder searches within, when a mechanic needs it to differ from the arena's own.
    /// A fight that wants you pressed against the wall sets a slightly larger box here so the search can
    /// reach spots the real bounds would round away from. Defaults to <see cref="Bounds"/>.
    /// </summary>
    public ArenaBounds? PathfindMapBounds;

    /// <summary>
    /// A wider floor for when nothing on <see cref="Bounds"/> is clear: the module's floor less only half the margin it
    /// keeps off a barrier that kills (<see cref="ModuleBase.BarrierMargin"/>). The margin is room to stop in, not
    /// safety, and a band of it is better than a certain hit. Null for a floor with no margin.
    /// </summary>
    public ArenaBounds? SpareBounds;

    public readonly List<ForbiddenZone> ForbiddenZones = [];
    public readonly List<Enemy> PotentialTargets = [];
    public List<ShapeDistance> TemporaryObstacles = [];
    public readonly List<Func<WPos, float>> GoalZones = [];
    public readonly List<(Angle center, Angle halfWidth, DateTime activation)> ForbiddenDirections = [];
    public readonly List<(BitMask players, DateTime activation, PredictedDamageType type, uint action)> PredictedDamage = [];

    /// <summary>
    /// Instance ID of the tank currently holding a mechanic that wants passing on, or 0 when no swap is
    /// called for. Whoever this is should drop aggro; any other tank should provoke.
    ///
    /// <para>BossmodReborn states this as text — "Provoke!" or "Pass aggro!" printed at whichever tank is
    /// reading. That is enough for a person playing one character and useless for a party being driven,
    /// where the plugin has to decide which of two characters does what. The identity is the decision;
    /// the words are a rendering of it.</para>
    /// </summary>
    public ulong TankSwapCurrentTank;

    /// <summary>When the swap has to be done by — the activation of the hit that will otherwise land on
    /// the same tank twice. <c>default</c> when unknown.</summary>
    public DateTime TankSwapBy;
    public readonly List<(SpecialMode mode, DateTime activation, DateTime finish)> SpecialModes = [];
    public readonly ActionQueue ActionsToExecute = new();

    // Intent a ported module expresses that is not about where to stand. Minerva presses no buttons, but a
    // module setting these is recording that this fight has an object you must click. InteractWithTarget is
    // published as Minerva.Hints.InteractTarget for the rotation plugin to click (2026-09-27); InteractWithOID is
    // not, since the one module using it (the Hall of the Novice) means an NPC whose dialogue must be walked.

    /// <summary>An interactable this fight requires (a lever, an aetheryte), by OID.</summary>
    public uint InteractWithOID;

    /// <summary>Which actor to interact with, once one matching <see cref="InteractWithOID"/> is found.</summary>
    public Actor? InteractWithTarget;

    /// <summary>Portals/teleporters in the arena: where each one is and where it puts you.</summary>
    /// <summary>
    /// Ways across the arena that the floor does not connect — the wolf platforms in M08S and their kin.
    /// <para>Collected by modules, not yet routed through: the solver works over a grid of cells and has
    /// no notion of an edge that skips space. See <see cref="Pathfinding.Teleporter"/>.</para>
    /// </summary>
    public readonly List<Pathfinding.Teleporter> Teleporters = [];

    /// <summary>Force the player's target, for fights that demand a specific one.</summary>
    public Actor? ForcedTarget;

    /// <summary>Force movement in a direction regardless of the pathfinder.</summary>
    public WDir ForcedMovement;

    /// <summary>Drag the forced target to this position (tank AI).</summary>
    /// <summary>Where a module would like the boss dragged to. Recorded; the method of the same
    /// name in BossmodReborn is the one modules actually call, so this is renamed out of its way.</summary>
    public WPos? DesiredTargetLocation;

    /// <summary>Statuses the player should cancel off themselves.</summary>
    /// <summary>Statuses the fight wants cancelled, with the source that applied each. The source matters:
    /// the same status id from a different caster is not the same problem.</summary>
    public readonly List<(uint StatusId, ulong SourceId)> StatusesToCancel = [];

    /// <summary>A cleansable debuff is out and someone should Esuna it.</summary>
    public BitMask ShouldCleanse;

    /// <summary>The mechanic wants a jump (knockback-immunity windows, some platform fights).</summary>
    public bool WantJump;

    /// <summary>The fight is starting and the player is still mounted.</summary>
    public bool WantDismount;

    /// <summary>
    /// The reach of the role-play kit being played (<see cref="QuestBattle.UnmanagedRotation"/>), 0 when none: Hien 3
    /// yalms, Y'shtola 25. While a kit plays the fight, it, not the job underneath, says whether uptime is melee
    /// (<see cref="UptimeTargeting.KitRole"/>).
    /// </summary>
    public float RoleplayKitRange;

    /// <summary>
    /// A quest battle script is running this solo duty (<see cref="QuestBattle.QuestBattle"/>): it says where to walk,
    /// what to click and what to fight, so the character goes to things rather than only dodging them.
    /// </summary>
    public bool QuestDriven;

    /// <summary>The walk a quest battle script still has ahead, in order, with heights; null when it wants none. The
    /// AI hands it to the navmesh follower whenever no danger needs answering (<see cref="QuestBattle.QuestBattle"/>).</summary>
    public IReadOnlyList<Vector3>? QuestTravel;

    /// <summary>How far a dodge may land from the cheapest safe spot, in yalms, so characters standing together do not
    /// all walk to the same cell (<see cref="LandingSpread"/>); 0 is off. Set per frame by the caller, with whose taste
    /// it is (<see cref="LandingSeed"/>).</summary>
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

    // --- forbidden zones ---
    // The arenaProjectionLayer pair is accepted and not read: a zone reaching this point has already been
    // judged against the viewer's floor by the component that raised it (see GenericAOEs.OnViewersFloor),
    // and hints carry no module to ask a second time. Present so BossmodReborn modules that pass a floor
    // through port unchanged.
    public void AddForbiddenZone(ShapeDistance shapeDistance, DateTime activation = default, ulong source = default,
        int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
        => this.AddZone(new ForbiddenZone(shapeDistance, activation, source));

    public void AddForbiddenZone(AOEShape shape, WPos origin, Angle rotation = default, DateTime activation = default, ulong source = default,
        int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
        => this.AddZone(new ForbiddenZone(shape.Distance(origin, rotation), activation, source));

    /// <summary>
    /// An AOE as forbidden ground. One that carries its own distance is read by it, as BossmodReborn does: that is how a
    /// module says "stand inside this" (the shape's inverted distance, drawn in the safe colour). Read by the shape
    /// instead, 21 such modules had the safe ground forbidden. Ogbunabali, 2026-11-22: for the two seconds before each
    /// Biting Wind the sand that blocks the push was forbidden and the rocks were not, and every toon was thrown.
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
    /// "Stand here" instructions: zones added at <see cref="DateTime.MaxValue"/> that forbid ground without
    /// limit, meaning everything except some region. BossmodReborn modules say "go to this spot" exactly this
    /// way, and BossmodReborn reads MaxValue as "always, but no hurry".
    ///
    /// <para>Here they were ignored outright. Every danger test skips a zone whose activation is past its
    /// deadline, MaxValue is past all of them, and so none of the 46 such calls across the modules (swept
    /// 2026-09-12) ever moved anyone. The Porta Decumana's orb soak was the one reported.</para>
    ///
    /// <para>They are kept apart from danger on purpose. <see cref="ForbiddenZones"/> still holds them, so
    /// <see cref="IsPositionSafe"/> and the radar behave as before, and every damage test still skips them by
    /// activation: being off the spot cancels no cast, overrides no hold and costs nothing from the cast
    /// budget, which is what "no hurry" means and what BossmodReborn does. Only the dodge's choice of where
    /// to stand reads them, through <see cref="Misplaced"/>.</para>
    ///
    /// <para>A bounded zone at MaxValue is not one of these. The Voidzone component's furthest tier and
    /// persistent scenery use MaxValue to mean "never", and a shape that ends cannot be an instruction to
    /// stand inside it.</para>
    /// </summary>
    public readonly List<ShapeDistance> PositioningZones = [];

    /// <summary>
    /// Set by the solver for its last-resort pass, when no answer honours both the positioning instructions
    /// and the real danger: a spot to stand on is never worth a hit.
    /// </summary>
    public bool PositioningSuspended;

    /// <summary>
    /// The module's positioning spot is worth holding until the last moment that still leaves time to get out, not only
    /// until what it stands in comes within the dodge's horizon. Opt-in, per frame; <see cref="Clear"/> resets it. The
    /// Chewchum bomb push (2026-11-07): the spot to push a bomb from is inside Sand Breath, and leaving at the horizon
    /// kept the player there two seconds of the six the bombs can be hit.
    /// </summary>
    public bool HoldPositioningLate;

    /// <summary>
    /// The walk back to uptime takes the way round ground that is already live (untimed or overdue) instead of standing
    /// behind it. Opt-in, per frame; <see cref="Clear"/> resets it. Loosefrox's quicksand pits (2026-11-07, replayed): out
    /// of Sand Breath after a bomb push, the line back crossed a pit and the character stood 22s behind it. Not on for
    /// every fight: on Borgny's poison trails it bought 10 points of uptime but more hits from the cone at ~160s
    /// (27 pulls replayed), which is the user's call.
    /// </summary>
    public bool WalkBackAroundLiveGround;

    /// <summary>
    /// The module says chasing the target is pointless right now: dodge, but make no walk for uptime. A boss that
    /// dashes corner to corner lands somewhere new every two seconds, and uptime walked the melee after it each time
    /// -- Accept No Imitators' Hellward Bound, 2026-09-26: Korha ran 31 yalms in five seconds, back and forth, and
    /// the boss came back to the middle anyway. Per frame, like every other hint; <see cref="Clear"/> resets it.
    /// </summary>
    public bool UptimeHeld;

    /// <summary>
    /// The fight calls the tank's long cooldowns itself (its tankbusters are announced as predicted damage), so a
    /// rotation should not spend them unasked. Published as Minerva.Hints.TankCooldownsOnCall.
    /// <para>The Final Verse (Quantum) has three hits in 62s that each need one: Spinelash (the invulnerability), then
    /// two sets of lashes 36s and 61s later. A rotation that spends its 120s and 90s cooldowns on damage taken
    /// early in the pull meets the second set with neither (the tank dead to it, 2026-11-28 17:15).</para>
    /// </summary>
    public bool TankCooldownsOnCall;

    /// <summary>
    /// Is this point outside ground a positioning instruction assigns?
    /// <para>Measured with no safety margin. The margin keeps a hitbox and a moment of lag away from the edge
    /// of an AOE; the edge of an assigned spot does not hurt, and these spots were sized for BossmodReborn's
    /// pathfinder, not ours. A one-yalm knockback landing spot (Diamond Dust slides) is a circle of radius
    /// one: at a one-yalm margin no point of it qualifies, at none the solver's one-yalm grid always has a cell
    /// inside, since no point is further than 0.71 yalms from a grid centre.</para>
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
    /// Does this shape forbid ground without end? Asked of eight points a hundred kilometres out. No AOE
    /// reaches that far, so only a shape that forbids "everything except" -- inverted, intersected, a
    /// half-plane -- can contain one. Decided by what the shape does rather than what class it is, so a
    /// module that builds its instruction from primitives nobody listed is still recognised.
    /// </summary>
    private static bool IsUnbounded(ShapeDistance shape)
    {
        const float far = 100000f;
        for (var i = 0; i < 8; ++i)
            if (shape.Distance(new WPos(0f, 0f) + (new Angle(i * (Angle.TwoPI / 8f)).ToDirection() * far)) <= 0f)
                return true;
        return false;
    }

    // --- enemy targeting (recorded; Minerva does not auto-target) ---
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

    /// <summary>Everything attackable is fair game: enemies held back as not yet fighting (undesirable) come up to 0, so
    /// the AI goes and pulls them. Forbidden and invincible ones stay where they are. BossmodReborn's quest scripts use
    /// it to clear a room.</summary>
    public void PrioritizeAll()
    {
        foreach (var e in this.PotentialTargets)
            if (e.Priority < 0 && e.Priority > Enemy.PriorityInvincible)
                e.Priority = 0;
    }

    /// <summary>Click the first targetable actor of <paramref name="oid"/>, or nothing if there is none: published as
    /// <c>Minerva.Hints.InteractTarget</c>. BossmodReborn calls this <c>InteractWithOID</c>, which here is a field.</summary>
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

    /// <summary>How many top-priority enemies a circle at <paramref name="origin"/> would hit; 0 if it would hit a
    /// forbidden one.</summary>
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

    /// <summary>The AOE goal where it catches at least <paramref name="minAOETargets"/>, scored above any single-target
    /// spot; else the single-target goal. BossmodReborn's, as written.</summary>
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

    // --- goal zones / obstacles / directions / predicted damage / special modes ---
    // TemporaryObstacles and GoalZones DO drive the auto-dodge (obstacles are avoided, goal zones bias
    // the dodge target). PredictedDamage (mitigation timing) and ForbiddenDirections (facing/gaze) and
    // SpecialModes are recorded for modules/inspection — they are outside an avoidance-only dodge's remit.
    public void AddSpecialMode(SpecialMode mode, DateTime activation, DateTime finish = default)
        => this.SpecialModes.Add((mode, activation, finish));
    /// <summary>
    /// The active special mode at <paramref name="now"/>, or <see cref="SpecialMode.Normal"/>. A mode counts
    /// as active once its activation has passed and until its finish (a default finish means "until cleared").
    /// </summary>
    public SpecialMode ActiveSpecialMode(DateTime now)
    {
        foreach (var (mode, activation, finish) in this.SpecialModes)
            if (activation <= now && (finish == default || finish > now))
                return mode;
        return SpecialMode.Normal;
    }

    /// <summary>
    /// True while any player action would punish — a Pyretic-style "stop everything" mechanic. Rotation
    /// plugins consume this (via the plugin's IPC) to hard-pause; movement is separately forbidden by
    /// <see cref="MustNotMove"/>.
    /// </summary>
    public bool MustNotAct(DateTime now) => this.ActiveSpecialMode(now) == SpecialMode.Pyretic;

    /// <summary>True while movement would punish (Pyretic-style, or a movement-only stand-still mechanic).</summary>
    public bool MustNotMove(DateTime now) => this.ActiveSpecialMode(now) is SpecialMode.Pyretic or SpecialMode.NoMovement;

    /// <summary>
    /// True while standing still would punish -- the other half of a stop-and-go mechanic.
    ///
    /// <para>Shinryu Paradox hands out both icons at once and the dodge only ever answered the stop half:
    /// the move half was recorded and dropped, so a character told to keep moving stood there, because
    /// nothing about the ground it was on was dangerous.</para>
    /// </summary>
    public bool MustKeepMoving(DateTime now) => this.ActiveSpecialMode(now) == SpecialMode.Freezing;

    /// <summary>
    /// When the next window that punishes acting begins, or null if none is known.
    /// <para>The boolean above is present tense, and a rotation that only reads present tense reacts one
    /// GCD too late: it has already committed a two-and-a-half second cast that resolves inside the
    /// mechanic. Knowing the window is coming is what lets it hold instead of interrupting.</para>
    /// </summary>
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
    /// How long the player can stand here and cast before something forces them to move — the budget a
    /// hardcast has to fit inside. <see cref="float.MaxValue"/> when nothing pending touches this spot.
    /// <para>It is not simply "when does the AOE land". Leaving costs time too, so a zone landing in six
    /// seconds that takes three to walk out of affords a three second cast, not a six second one. The walk
    /// is priced from the signed distance: inside a zone that value is how deep in you are, which is the
    /// distance back out, and the clearance margin is added because stopping on the rim is not clear.</para>
    /// <para>Matches BossmodReborn's <c>Hints.MaxCastTime</c> in meaning and units, so a consumer already
    /// asking BMR that question can ask this one the same way. BMR derives it from its pathfinder's leeway;
    /// this derives it from the geometry, which needs no solve and answers past the dodge's own horizon —
    /// a raise is eight seconds and the dodge only looks five ahead.</para>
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

    /// <summary>How far out of a zone the player has to walk to be clear of it by <paramref name="margin"/>.</summary>
    /// <remarks>
    /// Every primitive shape can answer this directly. What cannot is a boolean combination complex enough
    /// to fall back to <see cref="SDShapeCheck"/>, which reports ±1 for "in" and "out" and nothing about
    /// depth; those get searched instead, rings outward until one comes up clear. That search is expensive
    /// per grid cell, which is why the pathfinder avoids it, and free here — once a frame, for one point.
    /// </remarks>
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
            // the nearest way out, not a way out in every direction -- one clear bearing is an escape
            for (var i = 0; i < 8; ++i)
            {
                var a = (i * 45f).Degrees();
                if (!z.Contains(p + (a.ToDirection() * r)))
                    return r;
            }
        }

        return maxSearch; // hemmed in: charge the full search rather than pretend it is free
    }

    /// <summary>
    /// When the soonest gaze snapshots facing, or null if none is pending.
    /// <para>What a rotation needs is not "a gaze is happening" but how long it has: the game turns you
    /// toward your target when you act, so the question is whether the next ability resolves before or
    /// after the snapshot.</para>
    /// </summary>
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
    /// A goal zone that pulls the party toward wherever <paramref name="target"/> has to be dragged.
    ///
    /// <para>Returns a weight function for <see cref="GoalZones"/> rather than a position: the dodge is
    /// still free to refuse it, which is the point — "drag the boss over there" is a preference that must
    /// lose to "do not stand in the fire". Yields nothing when the target is already close enough, or when
    /// the module never declared it a target at all.</para>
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

    /// <param name="action">The cast that announces the damage (or, with no cast bar, the hit itself); 0 when the
    /// producer cannot name one. Published as Minerva.Hints.NextRaidwideActionId.</param>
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
    /// A graded pull toward a point: full weight on it, fading to nothing at <paramref name="maxDistance"/>.
    /// <para>Unlike <see cref="GoalSingleTarget"/>, which is a flat circle, this distinguishes "nearly there"
    /// from "just inside the edge" — so a solve that cannot reach the ideal spot still moves toward it
    /// rather than settling for any cell in the circle. Matches BossmodReborn's <c>GoalProximity</c>, which
    /// ported modules use to steer toward a specific safe spot (an isolated orb, a gap between cones).</para>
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
    /// Find a facing that satisfies every gaze arc resolving by <paramref name="deadline"/>.
    /// <para>Overlapping gazes are the case that needs answering: one eye is trivial — turn around — but a
    /// boss gazing from the centre while orbs gaze from around the arena can forbid so much of the circle
    /// that the remaining gap is nowhere near where you happen to be looking, or has closed entirely.
    /// Returning false is real information: it means no facing survives and something has to give.</para>
    /// <para>Exact for a union of arcs. If a gap exists, one of its ends is the edge of some arc, so testing
    /// the edges finds it — no sampling and no resolution to tune.</para>
    /// </summary>
    /// <summary>
    /// How far past a gaze's edge a turn aims. The game decides whether you are looking at an eye on its
    /// own clock, the rotation turns the character back toward its target on every action, and the turn
    /// itself interpolates over several frames -- so a heading that is only just outside the arc is not
    /// outside it by the time it matters. Wide enough to survive all three, narrow enough that a heading
    /// with room to spare is never spun further.
    /// </summary>
    public static readonly Angle GazeFacingMargin = 25f.Degrees();

    public bool TryFindSafeFacing(DateTime deadline, Angle preferred, out Angle facing)
        => !this.TryFindBestFacing(deadline, preferred, out facing, out var hit) || hit == 0;

    /// <summary>
    /// The facing hit by the fewest gazes, and how many that is. Zero means genuinely safe.
    /// <para>Whether a fully safe heading exists is not the interesting question in a fight built out of
    /// gazes. Four eyes spaced evenly around a player cover every heading between them — each forbids 90
    /// degrees, and 4x90 is the whole circle — so "no safe facing" is a normal state late in such a fight,
    /// not an error. Refusing to turn at all in that state is the worst available answer: it leaves the
    /// character looking wherever it happened to be looking, which may be into all of them. One gaze
    /// instead of three is the difference worth having.</para>
    /// <para>Returns false when nothing constrains facing at all.</para>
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
        // NOT "already outside the arc, so we are done". A heading one degree clear of a gaze is one twitch
        // from being inside it, and the twitch always comes: the rotation auto-faces the target on every
        // action and the dodge walks the character while the eye moves. Phantom Hydra, 2026-09-06 -- a
        // five-second gaze cast, and Minerva did not begin turning until 0.7s before the snapshot, because
        // until then the facing was technically clear. It reached 35 degrees of the 70 it wanted and the
        // gaze landed. So a clear-but-marginal facing is improved during the cast, while the scoring below
        // still leaves a facing with real room alone (clearance is capped at the margin, then the shortest
        // turn wins, and no turn at all is the shortest).

        // Candidates are the arc edges pushed out by a real margin, plus the heading directly opposite
        // each arc, which is where the clearance is greatest when there is only one eye. Coverage only
        // changes at an edge, so a fewest-hit heading is always at one of these or where we already point.
        //
        // The margin is the whole point, and a death taught it. Eye to Eye, 2026-09-06: the character was
        // looking straight into a 45-degree arc and the chosen heading was a 46-degree turn -- one degree
        // clear of Minerva's own model of the arc. Against the rotation auto-facing the boss back, the
        // interpolation taking a few frames, and the server snapshotting on its own clock, one degree is
        // nothing, and the user was petrified on almost every gaze cycle with the eye glyph showing red
        // the whole time. Turning away means turning CLEAR, as BossmodReborn does by spinning right around.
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

            // Fewer gazes always wins. Among equals, clearance up to the margin: a heading a hair outside
            // an arc is worth no more than the one inside it once anything nudges the character. Only when
            // both are clear enough does the shorter turn decide, so a safe facing is never spun for gain
            // it does not need.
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
    /// Is it safe to BE at <paramref name="to"/> right now — inside the arena, and clear of every forbidden
    /// zone and standing obstacle?
    ///
    /// <para>Deliberately not time-aware, matching BossmodReborn's <c>IsPositionSafe</c>: it answers about
    /// the zones that exist at this moment, not about what is coming. A consumer that needs "safe for the
    /// next N seconds" wants <see cref="MaxCastTime"/> instead — that is the question a hard-cast raise is
    /// really asking, and the two are not interchangeable.</para>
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
    /// Is a dash from <paramref name="from"/> to <paramref name="to"/> safe?
    ///
    /// <para>The destination has to be safe, and on an irregularly-shaped arena the straight line must not
    /// leave the floor on the way — a dash across the mouth of a horseshoe ends somewhere legal having
    /// crossed somewhere that is not. Only checked for custom bounds, where that is possible; a circle or
    /// a square cannot be left and re-entered in a straight line.</para>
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

    /// <summary>True if a point sits inside a standing obstacle (always dangerous, no activation time).</summary>
    /// <summary>
    /// When set, ground nobody has stood on is treated as an obstacle.
    /// <para>Only for content with no module, where the "arena" is a guess. The guess is a rectangle fitted
    /// round where the party has been, so a circular arena hands the dodge four corners of nothing and a
    /// smaller arena inside a larger room hands it the whole room. Occult Crescent, 2026-09-07: a toon was
    /// steered out of a critical engagement and into the death barrier. A module's own bounds are authored
    /// and are left alone; this is the guess admitting what it does not know.</para>
    /// </summary>
    public KnownGround? WalkableGround;

    /// <summary>
    /// Ground the navmesh says is walkable and reachable from the player, counted as known ground alongside
    /// <see cref="WalkableGround"/>. Only where the arena is a guess and the mesh is trusted (<see cref="MeshGround.UsedIn"/>).
    /// <para>Footprints alone bent every walk in an open zone along where the party had been: Eureka Hydatos, 2026-12-12,
    /// Korha walked an L to an Unfound Ogre across open grass, and down a slope by the long way round, because the straight
    /// line crossed ground nobody had stood on. The mesh knows that ground. It does not know a critical engagement's death
    /// barrier, which is why footprints were made the rule, so it is used only where there are none.</para>
    /// </summary>
    public MeshGround? WalkableMesh;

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
    /// Like <see cref="InImminentDanger(WPos, DateTime)"/>, but also rejects a point within <paramref name="margin"/>
    /// of a danger zone (sampled on a ring around it). Used to pick a dodge target that keeps clearance from the
    /// AOE edge — accounting for hitbox, reaction, and stopping distance — instead of landing right against it.
    /// </summary>
    /// <summary>
    /// Seconds until this spot becomes lethal, or <see cref="float.MaxValue"/> when nothing there is
    /// coming. Zero when it already is. This is the question a route has to ask that a yes/no danger test
    /// cannot answer: crossing a telegraph that fires in five seconds is free, crossing the one that fires
    /// in half a second is a death, and both look identical to <see cref="InImminentDanger"/>.
    /// </summary>
    public float SecondsUntilDangerAt(WPos p, DateTime now, float margin)
        => this.SecondsUntilDangerAt(p, now, margin, null);

    /// <param name="leaving">
    /// A point the character is currently standing on. Zones that already cover it are skipped, so the
    /// answer is "how long until something NEW catches this spot" rather than "how long until anything
    /// does". Only a walk starting inside danger needs this; pass null everywhere else.
    /// </param>
    /// <param name="leavingMargin">How close to a zone <paramref name="leaving"/> must be for the walk to count as
    /// leaving it; the safety margin when not given. 0 counts only the zones the start is inside.</param>
    public float SecondsUntilDangerAt(WPos p, DateTime now, float margin, WPos? leaving, float? leavingMargin = null)
    {
        if (this.InObstacle(p))
            return 0f;
        var soonest = float.MaxValue;
        foreach (var z in this.ForbiddenZones)
        {
            // a stand-here instruction is never danger (see ZoneTouches)
            if (z.Activation == DateTime.MaxValue || !Touches(z, p, margin))
                continue;
            if (leaving is { } start && Touches(z, start, leavingMargin ?? margin))
                continue;
            var seconds = z.Activation == default ? 0f : (float)(z.Activation - now).TotalSeconds;
            soonest = MathF.Min(soonest, MathF.Max(seconds, 0f));
        }

        return soonest;
    }

    /// <summary>
    /// Does this zone cover the point, allowing for the safety margin?
    ///
    /// <para>A shape that can measure answers directly: "within margin" is a signed distance below it. The
    /// ring probe is only for shapes that cannot, and it costs nine evaluations per point -- on a
    /// line-of-sight zone across a full grid search that was most of the solve. Every primitive measures
    /// now, so what still lands there is the complex boolean combinations.</para>
    ///
    /// <para>Less-or-equal, not less-than. At margin 0 this has to agree with Contains, which is
    /// "distance &lt;= 0": a cell exactly on the edge of an AOE is inside it, not clear of it. With
    /// less-than the solver was free to stop dead on the rim of a circle whose radius happened to land on
    /// the grid.</para>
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
    /// Would every step of the walk from <paramref name="from"/> to <paramref name="to"/> still be safe by
    /// the time the character got there? Sampled every couple of yalms, because the question is only
    /// whether some piece of the walk fires before it is crossed.
    ///
    /// <para>Danger the walk is LEAVING does not count against it. Standing inside a circle that fires in
    /// half a second, every sample near the start is inside that circle too, so the walk out of it reported
    /// itself unwalkable -- and the caller asking is the commitment, which then threw the escape away and
    /// picked a fresh one, every frame, for the whole dodge. Elm Gigas, 2026-09-06: 116 target jumps over
    /// eight yalms in one fight, 75 of them back to where they came from within three seconds, 105 with no
    /// intervening frame at all. A zone already covering the starting point is the reason for the walk, not
    /// an objection to it; a zone that catches the path further on still is.</para>
    /// </summary>
    /// <param name="leavingMargin">See <see cref="SecondsUntilDangerAt(WPos, DateTime, float, WPos?, float?)"/>: 0 holds
    /// a walk that starts beside a zone, within the margin but outside it, to the zone like any other.</param>
    public bool WalkIsClear(WPos from, WPos to, DateTime now, float margin, float moveSpeed, float? leavingMargin = null)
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
            if (this.SecondsUntilDangerAt(from + (step * along), now, margin, from, leavingMargin) <= (along / moveSpeed) + 0.3f)
                return false;
        }

        return true;
    }

    /// <summary>
    /// How far this point sits from the nearest thing that will hurt it, in yalms, stopping at
    /// <paramref name="cap"/> because more room than that changes no decision. Zero inside danger.
    /// <para>Safety is otherwise a yes-or-no test against the safety margin, which is the right test for
    /// "may I stand here" and the wrong one for "where is best". Accept No Imitators, 2026-09-07: three
    /// 90-degree cones from the arena centre leave three 30-degree wedges, and a wedge is only as wide as
    /// its radius allows -- about a yalm across at four yalms out, five at twenty. Every cell in the wedge
    /// passed the margin test, so the dodge kept the nearest one, which was the narrowest one, and the
    /// character was clipped three times threading a gap barely wider than itself.</para>
    /// <para>Zones that cannot measure a distance are skipped rather than probed. This runs per cell of the
    /// solver's grid, and the ring probe those shapes need costs nine evaluations; a shape that cannot say
    /// how far away it is simply does not contribute room.</para>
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
    /// Every enemy worth considering this frame: targetable, hostile and alive, at ordinary priority while it is in
    /// combat and <see cref="Enemy.PriorityUndesirable"/> while it is not, so nothing here ever reads as "go and pull
    /// that".
    /// <para>With <paramref name="ours"/>, "in combat" means in combat with us: its target is one of ours. That is half
    /// of BossmodReborn's rule (aggro table, or attacking the party, else passive); the aggro table is not synced, so a
    /// module fight keeps plain "in combat", where the boss of a public fight is often on a stranger. Trash passes it.
    /// Out in the open everything is in combat with someone: Rosa, Occult Crescent, 2026-10-19, with no module loaded,
    /// ran from one stranger's mob to the next until the AI was switched off.</para>
    /// <para>Modules seed this so their priority calls have something to act on; trash seeds it so the walk back to
    /// uptime has a target at all.</para>
    /// <para>A boss's part counts. The Decaying Gourmand, 2026-10-11: the Voracious Maw is one, it was never in this
    /// list, and so no module could have said "kill that first" while Korha sat inside it for 12.8s.</para>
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
    /// With nothing ranked above the default, raise every engaged enemy (priority 0) to 1; the order among them is
    /// unchanged. For a fight that goes on after its primary dies: the dodge walks to a ranked enemy or the live
    /// primary, and Daedalus retargets only to ranked ones, so an unranked survivor was walked to by nobody (Younger
    /// Tablitaur's Elder and Loosefrox's Chewchum Popoto, 2026-10-25: 17-29y off, untargeted, for 21-81s).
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
        // An untargetable actor is never seeded into PotentialTargets, so the loop below cannot see it and used to
        // call it fair game. Shinryu Paradox is the case: the body goes untargetable when the Hollow King spawns but
        // stays in the world ~53s longer (2026-09-20: 265.7s -> 318.8s), and as the primary actor it kept winning
        // the walk back to uptime while the rotation was on the Hollow King.
        if (!a.IsTargetable)
            return true;
        foreach (var e in this.PotentialTargets)
            if (e.Actor == a)
                return e.Priority <= Enemy.PriorityInvincible;
        return false;
    }

    /// <summary>
    /// Enemy statuses that mean "cannot be damaged", gathered from the modules that already check for them
    /// (325, 775, 671, 4410, 4875 -- all Invincibility on bosses or adds). 1570 is deliberately absent: it is the
    /// player-side cutscene invincibility. Directional wards (1125) are not total, so they are left to modules.
    /// </summary>
    private static readonly uint[] InvincibleStatusIds = [325, 775, 671, 4410, 4875];

    /// <summary>
    /// Marks every potential target that is invincible by status, or no longer targetable, as
    /// <see cref="Enemy.PriorityInvincible"/>. Runs after the module has built its hints, so a fight whose module
    /// never flagged its invulnerable phase still stops the walk back to the boss -- and the forbidden list
    /// published over IPC picks it up too, so the rotation drops the target on the same frame.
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
    /// Distances closer than this count as the same distance when choosing between targets. Veyn's BossMod clamps at
    /// three yalms for exactly one reason, stated in its own comment: without it the choice flips between two mobs
    /// standing near each other, sometimes every frame, and the character shuffles between them instead of fighting.
    /// </summary>
    public const float SameDistance = 3f;

    /// <summary>
    /// Which enemy the character should be on: the highest priority anything raised above the default, and among
    /// those the nearest -- with distances under <see cref="SameDistance"/> counted as equal, the character's own
    /// target winning that tie, and the previous choice winning it next. Null when nothing is raised, so an ordinary
    /// boss fight still keys on the primary actor.
    /// </summary>
    public Actor? BestPrioritisedTarget(WPos player, ulong currentTargetID, ulong previousChoiceID)
        => this.BestTarget(player, currentTargetID, previousChoiceID, 1);

    /// <summary>
    /// The same choice among everything already in the fight, whatever its priority: what to walk to in trash, where
    /// nothing raises anything and there may be no target of one's own. Out-of-combat enemies are never candidates,
    /// so this cannot start a pull. BossmodReborn's AI answers the same question the same way -- current target if it
    /// is still worth hitting, else the nearest.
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

    public bool InImminentDanger(WPos p, DateTime deadline, float margin)
    {
        if (this.InObstacle(p))
            return true;

        foreach (var z in this.ForbiddenZones)
            if (z.Activation <= deadline && Touches(z, p, margin))
                return true;

        return false;
    }

    /// <summary>What the route grid needs to know about one cell: whether it is dangerous by the deadline,
    /// which zones make it so, and how long until anything at all covers it.</summary>
    public readonly record struct CellDanger(bool Risky, ulong Zones, float SecondsUntilDanger);

    /// <summary>
    /// All three of those in one pass over the zone list.
    ///
    /// <para>The grid used to ask them separately -- <see cref="InImminentDanger(WPos, DateTime, float)"/>,
    /// then <see cref="ImminentZonesAt"/>, then <see cref="SecondsUntilDangerAt(WPos, DateTime, float)"/>
    /// -- which measured every zone against the same point up to three times, for every risky cell, on
    /// every rung, on every frame. In a fight whose zones cover the floor that is most of the grid: 36
    /// zones over 3,600 cells is a quarter of a million evaluations per grid, tripled.</para>
    ///
    /// <para>Obstacles are the caller business here: the grid already knows which cells are solid and only
    /// asks about the ones that are not, so repeating that test per cell would be the fourth scan this
    /// exists to remove.</para>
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
            // a stand-here instruction is never danger (see ZoneTouches); its distance was measured and thrown away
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

    // Which zones touch each cell of the grids last asked about; see ZoneTouches. Two, because a solve asks at its safety
    // margin and again at none, and with one the two kept replacing each other: four measurings of the same zones on one
    // Elm Gigas frame, 2026-10-19.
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

    /// <summary>The route grids of the solve under way, shared by every attempt in it that asks the same question; null
    /// between solves. See <see cref="ArenaPathfinder.Solve"/>.</summary>
    internal List<RouteGrid>? SolveGrids;

    // The answers above belong to this frame's zones. Clear drops them without dropping the arrays, which are reused:
    // emptying the zone list alone was not enough, since a frame with no zones then "matched" it, and the last
    // frame's answers came back naming zones that no longer existed (ArgumentOutOfRangeException, 2026-09-27).
    private ForbiddenZone[] touchZones = [];

    /// <summary>
    /// For every cell of a grid, one bit per forbidden zone that touches it (within <paramref name="margin"/>) --
    /// the expensive half of <see cref="DangerAt"/>, and the half that does not depend on the deadline.
    ///
    /// <para>A solve builds up to seven route grids on the same cells, one per deadline it tries, and each measured
    /// every zone against every cell again. Elm Gigas, 2026-09-26: 32 orbiting capsules, and 34ms of a 36ms solve
    /// was those seven grids asking the same question -- re-solved several times a second, it was the frame drops
    /// the user saw whenever the arena filled with AOEs. Measured once, each grid now only applies its deadline.</para>
    ///
    /// <para>Kept until the zones or the grid change, and dropped by <see cref="Clear"/> every frame, so a shape
    /// whose geometry reads live state can never be answered from the frame before. Null with more than 64
    /// zones, where one bit per zone no longer fits; the caller measures directly then.</para>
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

        // Zone by zone, over only the cells its bounding circle reaches; everything else stays untouched, which is what
        // measuring it would have said.
        for (var k = 0; k < zones.Count; ++k)
        {
            var zone = zones[k];
            // A stand-here instruction (PositioningZones) is never danger: every reader of these bits ignores a zone
            // that is not live or risky, which it never is. It also has no bounding circle, so it was measured at every
            // cell of both tables: 5,414 times a solve for Lauda's Overpowering Point aim, 2026-11-03.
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

    /// <summary><see cref="DangerAt"/> for a cell whose touching zones are already known (<see cref="ZoneTouches"/>):
    /// the same three answers, by the same arithmetic, without measuring anything.</summary>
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
    /// Which forbidden zones make this point imminent danger, by the same test as
    /// <see cref="InImminentDanger(WPos, DateTime, float)"/>: one bit per zone, by its index in
    /// <see cref="ForbiddenZones"/>. Zones past the 64th share the last bit, so beyond that two zones can be
    /// mistaken for one; obstacles are not included.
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
/// A minimal stand-in for BossmodReborn's action queue so ported components that push heal/utility
/// actions compile. Minerva's auto-dodge does not execute actions, so these are recorded only.
/// </summary>
public sealed class ActionQueue
{
    public static class Priority
    {
        public const float Minimal = 0f, Low = 1000f, Medium = 2000f, High = 3000f, VeryHigh = 4000f;

        // BossmodReborn's manual tiers, for modules that say "press this NOW". They sit above the
        // general-purpose band on purpose: a module reaching for ManualEmergency is describing a fight
        // where the action is the only correct thing to do -- the duty action on Fordola, an immunity
        // before a knockback -- and a rotation weighing it against its own dps priorities would get it
        // wrong. Minerva records the queue rather than pressing anything, so these are advice.
        public const float ManualOGCD = 4001f, ManualGCD = 4999f, ManualEmergency = 9000f;
    }

    public readonly List<(ActionID action, Actor? target, float priority, float castTime, Vector3 targetPos, Angle? facingAngle)> Entries = [];

    /// <summary>
    /// Record an action the fight wants pressed. <paramref name="targetPos"/> is for ground-targeted
    /// actions — a duty's magitek cannon aimed at a spot rather than at an actor.
    /// <para>BossmodReborn's Push carries <c>expire</c> and <c>delay</c> between priority and castTime, so
    /// a 4th POSITIONAL argument means something different there than here. Every current call site names
    /// its arguments, which is what makes the divergence harmless; keep it that way.</para>
    /// </summary>
    public void Push(ActionID action, Actor? target, float priority, float castTime = default, Vector3 targetPos = default, Angle? facingAngle = null)
        => this.Entries.Add((action, target, priority, castTime, targetPos, facingAngle));

    public void Clear() => this.Entries.Clear();
}
