using System.Reflection;

namespace Minerva;

/// <summary>
/// An encounter module: owns the arena, the active <see cref="ModuleComponent"/>s and the state machine, and passes
/// world events on to the components.
/// </summary>
public abstract class ModuleBase : IDisposable
{
    public readonly WorldState World;
    public readonly Actor PrimaryActor;
    /// <summary>The party, under the name BossmodReborn modules call it.</summary>
    public PartyState Raid => this.World.Party;

    public WPos Center;
    public ArenaBounds Bounds;

    /// <summary>BossmodReborn's flag, recorded but not acted on: Minerva activates on proximity and combat.</summary>
    public readonly bool OnlyLoadIfTargetable;

    /// <summary>Set by the renderer each frame before drawing; components draw through it.</summary>
    public Arena Arena = null!;

    /// <summary>BossmodReborn's name for <see cref="Arena"/>, used in its drawing code.</summary>
    public Arena MiniArena => this.Arena;

    // Arena has the same three queries, but it is null whenever the radar is not drawing.

    public bool InBounds(WPos p) => this.Bounds.Contains(this.Center, p);

    /// <summary>Distance from <paramref name="origin"/> along <paramref name="dir"/> to the arena edge.</summary>
    public float IntersectRayBounds(WPos origin, WDir dir) => this.Bounds.IntersectRay(this.Center, origin, dir);

    public WPos ClampToBounds(WPos position)
    {
        if (this.InBounds(position))
            return position;
        var dir = position - this.Center;
        var dist = dir.Length();
        if (dist < 1e-6f)
            return position;
        dir /= dist;
        return this.Center + dir * MathF.Min(dist, this.IntersectRayBounds(this.Center, dir));
    }


    private readonly List<ModuleComponent> components = [];
    private readonly EventSubscriptions subscriptions;
    private readonly HashSet<(byte index, uint state)> seenMapEffects = [];
    private StateMachineBuilder? states;
    private bool machineBroken; // the state machine threw: it stops where it was, the components keep going
    private bool moduleUpdateBroken; // UpdateModule threw: not called again for this encounter

    protected ModuleBase(WorldState world, Actor primary, WPos center, ArenaBounds bounds, bool onlyLoadIfTargetable = false)
    {
        this.World = world;
        this.PrimaryActor = primary;
        this.Center = center;
        this.Bounds = bounds;
        this.OnlyLoadIfTargetable = onlyLoadIfTargetable;

        this.subscriptions = new EventSubscriptions(
            world.Actors.Added.Subscribe(this.OnActorCreated),
            world.Actors.Removed.Subscribe(this.OnActorDestroyed),
            world.Actors.IsDeadChanged.Subscribe(a => { if (a.IsDead) this.Dispatch(c => c.OnActorDeath(a)); }),
            world.Actors.CastStarted.Subscribe(a =>
            {
                if (a.CastInfo == null)
                    return;
                this.Dispatch(c => c.OnCastStarted(a, a.CastInfo));
            }),
            world.Actors.CastFinished.Subscribe((a, cast) => this.Dispatch(c => c.OnCastFinished(a, cast))),
            world.Actors.CastEvent.Subscribe((a, e) => this.Dispatch(c => c.OnEventCast(a, e))),
            world.Actors.StatusGain.Subscribe(this.DispatchStatusGain),
            world.Actors.StatusLose.Subscribe(this.DispatchStatusLose),
            world.Actors.Tethered.Subscribe(this.DispatchTethered),
            world.Actors.Untethered.Subscribe(this.DispatchUntethered),
            world.Actors.IconAppeared.Subscribe((a, e) => this.Dispatch(c => c.OnEventIcon(a, e.IconID, e.TargetID))),
            world.Actors.VFXAppeared.Subscribe((a, e) => this.Dispatch(c => c.OnEventVFX(a, e.VFXID, e.TargetID))),
            world.Actors.ModelStateChanged.Subscribe((a, s) => this.Dispatch(c => c.OnActorModelStateChange(a, s, a.ModelState.AnimState1, a.ModelState.AnimState2))),
            world.Actors.ActionTimelineEvent.Subscribe((a, id) => this.Dispatch(c => c.OnActorPlayActionTimelineEvent(a, id))),
            world.Actors.EventStateChanged.Subscribe((a, v) => this.Dispatch(c => c.OnActorEventStateChange(a, v))),
            world.Actors.RenderflagsChanged.Subscribe((a, f) => this.Dispatch(c => c.OnActorRenderflagsChange(a, f))),
            world.Actors.EStateChanged.Subscribe((a, s) => this.Dispatch(c => c.OnActorEState(a, s))),
            world.Actors.EAnimChanged.Subscribe((a, s) => this.Dispatch(c => c.OnActorEAnim(a, s))),
            world.MapEffect.Subscribe(this.OnMapEffectOp));
    }

    /// <summary>
    /// Create the paired <c>&lt;Name&gt;States</c> builder. A module with no states starts its machine here; one with
    /// states starts on the pull (<see cref="Update"/>), so its timeline counts from the fight.
    /// </summary>
    public void BuildStates()
    {
        // Bound by name, <ModuleClass>States. A port whose class and file names disagree gets no state machine;
        // ModuleRegistry.UnboundStates() finds those. Do not scan the assembly here: that is unsafe outside the game.
        var statesType = this.GetType().Assembly.GetType(this.GetType().FullName + "States");
        if (statesType != null)
            this.states = (StateMachineBuilder)Activator.CreateInstance(statesType, this)!;
        // Unguarded: a component that throws on construction fails the module, and the module manager tries again later.
        if (this.states is { Timeline.Count: 0 } stateless)
            this.StateMachine.Start(stateless.Phases);
    }

    private void StartMachine()
    {
        try
        {
            this.StateMachine.Start(this.states!.Phases);
        }
        catch (Exception ex)
        {
            this.machineBroken = true;
            var e = ex.GetBaseException();
            this.ReportError($"State machine threw starting ({e.GetType().Name}: {e.Message}); it stays where it was for the rest of the encounter.");
        }
    }

    /// <summary>This module, so the porter's <c>Module.Center</c> and <c>Module.Bounds</c> also compile inside a module class.</summary>
    protected ModuleBase Module => this;

    /// <summary>Display preferences, under BossmodReborn's name.</summary>
    public static BossModuleConfig WindowConfig => ConfigRoot.Instance.Get<BossModuleConfig>();

    /// <summary>When the current phase began; <c>default</c> before the machine starts.</summary>
    public DateTime PhaseEnteredAt => this.StateMachine.PhaseEnteredAt;

    /// <summary>Zero-based index of the phase currently running, or -1 before the machine starts.</summary>
    public int CurrentPhase => this.StateMachine.ActivePhaseIndex;

    /// <summary>The running machine, under BossmodReborn's name.</summary>
    public StateMachine StateMachine => field ??= new StateMachine(this);

    /// <summary>The declared states in order; empty when the module has no states class.</summary>
    public IReadOnlyList<StateMachineBuilder.State> Timeline => this.states?.Timeline ?? [];

    /// <summary>
    /// The last phase has an end condition of its own, not just its boss dying, so the module runs until that holds
    /// (see <see cref="ModuleLifetime"/>).
    /// </summary>
    public bool HasOwnEnd => this.states is { Phases.Count: > 0 } s && s.Phases[^1].Transition != null && !s.Phases[^1].EndsOnDeath;

    /// <summary>The end condition of <see cref="HasOwnEnd"/> has held.</summary>
    public bool Finished => this.StateMachine.Finished;

    /// <summary>For CheckPull: start when a specific enemy engages, not when the player does.</summary>
    public bool IsActorInCombat(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && a.InCombat && !a.IsDeadOrDestroyed)
                return true;
        return false;
    }

    public bool AnyTargetable(uint[] oids)
    {
        for (var i = 0; i < oids.Length; ++i)
            if (this.AnyTargetable(oids[i]))
                return true;
        return false;
    }

    /// <summary>BossmodReborn's name for <see cref="AnyTargetable(uint)"/>.</summary>
    public bool IsAnyActorTargetable(uint oid) => this.AnyTargetable(oid);

    public bool AnyTargetable(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && a.IsTargetable && !a.IsDeadOrDestroyed)
                return true;
        return false;
    }

    // BossmodReborn's helpers for phase-end conditions.
    public Actor? GetActor(ulong instanceID) => this.World.Actors.Find(instanceID);

    /// <summary>
    /// The first actor of <paramref name="oid"/>, or null. Needed beside the instance-id overload: without it
    /// <c>GetActor((uint)OID.X)</c> widens the OID to an instance id and finds nothing.
    /// </summary>
    public Actor? GetActor(uint oid)
    {
        var actors = this.Enemies(oid);
        return actors.Count != 0 ? actors[0] : null;
    }

    /// <summary>The first targetable, living candidate, or null.</summary>
    public static Actor? GetActiveActor(List<Actor> candidates)
    {
        for (var i = 0; i < candidates.Count; ++i)
            if (candidates[i].IsTargetable && !candidates[i].IsDead)
                return candidates[i];
        return null;
    }

    /// <summary>The candidates that are targetable and alive.</summary>
    public static List<Actor> GetActiveActors(List<Actor> candidates)
    {
        var result = new List<Actor>(candidates.Count);
        for (var i = 0; i < candidates.Count; ++i)
            if (candidates[i].IsTargetable && !candidates[i].IsDead)
                result.Add(candidates[i]);
        return result;
    }

    public bool AllDeadOrDestroyed(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && !a.IsDeadOrDestroyed)
                return false;
        return true;
    }

    public bool AllDeadOrDestroyed(uint[] oids)
    {
        foreach (var a in this.World.Actors)
            if (!a.IsDeadOrDestroyed && Array.IndexOf(oids, a.OID) >= 0)
                return false;
        return true;
    }

    public bool IsAnyActorInCombat(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && a.InCombat && !a.IsDeadOrDestroyed)
                return true;
        return false;
    }

    public bool IsAnyActorInCombat(uint[] oids)
    {
        foreach (var a in this.World.Actors)
            if (a.InCombat && !a.IsDeadOrDestroyed && Array.IndexOf(oids, a.OID) >= 0)
                return true;
        return false;
    }

    public bool IsAnyActorInBoundsInCombat(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && a.InCombat && !a.IsDeadOrDestroyed && this.Bounds.Contains(this.Center, a.Position))
                return true;
        return false;
    }

    public bool IsAnyActorInBoundsInCombat(uint[] oids)
    {
        foreach (var a in this.World.Actors)
            if (a.InCombat && !a.IsDeadOrDestroyed && Array.IndexOf(oids, a.OID) >= 0 && this.Bounds.Contains(this.Center, a.Position))
                return true;
        return false;
    }

    public bool AllDeadOrDestroyedInBounds(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && !a.IsDeadOrDestroyed && this.Bounds.Contains(this.Center, a.Position))
                return false;
        return true;
    }

    public bool AllDeadOrDestroyedInBounds(uint[] oids)
    {
        foreach (var a in this.World.Actors)
            if (!a.IsDeadOrDestroyed && Array.IndexOf(oids, a.OID) >= 0 && this.Bounds.Contains(this.Center, a.Position))
                return false;
        return true;
    }

    /// <summary>True once map-effect <paramref name="index"/> has been observed in state <paramref name="state"/>.</summary>
    public bool SawMapEffect(byte index, uint state) => this.seenMapEffects.Contains((index, state));

    /// <summary>Returns void, as BossmodReborn's does, so a state machine can pass it as a method group.</summary>
    public void ActivateComponent<T>() where T : ModuleComponent => this.ActivateComponent(typeof(T));

    public ModuleComponent ActivateComponent(Type componentType)
    {
        var existing = this.FindComponent(componentType);
        if (existing != null)
            return existing;
        var comp = (ModuleComponent)Activator.CreateInstance(componentType, this)!;
        this.components.Add(comp);
        this.IntroduceWorld(comp);
        return comp;
    }

    /// <summary>
    /// Tell a newly activated component about the world as it already is, as BossmodReborn's <c>ActivateComponent</c>
    /// does. A component only hears changes, so anything already there would be missing (Iambe's Winsome Seeds).
    /// A replay hides the need: most of its opening snapshot arrives as new actors.
    /// </summary>
    private void IntroduceWorld(ModuleComponent comp)
    {
        try
        {
            foreach (var actor in this.World.Actors)
            {
                if (actor.Type is ActorType.Player or ActorType.Pet or ActorType.Chocobo or ActorType.Buddy)
                    continue;
                comp.OnActorCreated(actor);
                if (actor.CastInfo is { } cast && cast.IsSpell())
                    comp.OnCastStarted(actor, cast);
                if (actor.IsTargetable)
                    comp.OnActorTargetable(actor);
                else
                    comp.OnActorUntargetable(actor);
                if (actor.IsDead)
                    comp.OnActorDeath(actor);
                comp.OnActorRenderflagsChange(actor, actor.Renderflags);
                comp.OnActorEventStateChange(actor, actor.EventState);
                if (actor.Tether.ID != default)
                    comp.OnTethered(actor, actor.Tether);
                for (var i = 0; i < actor.Statuses.Length; ++i)
                    if (actor.Statuses[i].ID != default)
                        comp.OnStatusGain(actor, ref actor.Statuses[i]);
            }
        }
        catch (Exception ex)
        {
            this.ReportError(comp, $"threw being told the world as it is: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void DeactivateComponent<T>() where T : ModuleComponent => this.DeactivateComponent(typeof(T));

    public void DeactivateComponent(Type componentType)
    {
        var c = this.FindComponent(componentType);
        if (c != null)
            this.components.Remove(c);
    }

    public void ClearComponents(Predicate<ModuleComponent> condition) => this.components.RemoveAll(condition);

    private ModuleComponent? FindComponent(Type componentType)
    {
        for (var i = 0; i < this.components.Count; ++i)
            if (componentType.IsInstanceOfType(this.components[i]))
                return this.components[i];
        return null;
    }

    public T? FindComponent<T>() where T : ModuleComponent
    {
        for (var i = 0; i < this.components.Count; ++i)
            if (this.components[i] is T t)
                return t;
        return null;
    }

    public IReadOnlyList<ModuleComponent> Components => this.components;

    /// <summary>Hook for modules whose arena is not fixed. Called before components update.</summary>
    protected virtual void OnUpdate()
    {
    }

    public void Update()
    {
        // BossmodReborn calls this every frame until its state machine starts, and starts it when CheckPull says so.
        if (!this.Pulled)
        {
            if (this.PullCheck())
                this.Pulled = true;
            else
                this.UpdatePreModuleActivation();
        }

        if (this.Pulled && !this.joined && this.Raid.Player() is { } player && this.InBounds(player.Position))
            this.joined = true;

        this.OnUpdate();

        // a module with states starts on the pull; one without started when it was built
        if (!this.StateMachine.Started && this.states != null && this.Pulled)
            this.StartMachine();

        if (this.StateMachine.Started)
        {
            // Before the machine, unlike BossmodReborn: a phase that ends when an actor dies reads what the module
            // finds here (Another Mount Rokkon's first trash pack).
            if (!this.moduleUpdateBroken)
            {
                try
                {
                    this.UpdateModule();
                }
                catch (Exception ex)
                {
                    this.moduleUpdateBroken = true;
                    var e = ex.GetBaseException();
                    this.ReportError($"UpdateModule threw ({e.GetType().Name}: {e.Message}); it is not called again for this encounter.");
                }
            }

            if (!this.machineBroken)
            {
                try
                {
                    this.StateMachine.Update();
                }
                catch (Exception ex)
                {
                    this.machineBroken = true;
                    var e = ex.GetBaseException();
                    this.ReportError($"State machine threw ({e.GetType().Name}: {e.Message}); it stays in state {this.StateMachine.ActiveState?.ID:X} for the rest of the encounter.");
                }
            }
        }

        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].Update();
    }

    public void DrawArena(int pcSlot, Actor pc)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].DrawArenaBackground(pcSlot, pc);
        this.Arena.DrawBoundary();
        this.DrawEnemies(pcSlot, pc);
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].DrawArenaForeground(pcSlot, pc);
        this.DrawArenaForeground(pcSlot, pc);
    }

    /// <summary>Module-level drawing, on top of every component's.</summary>
    protected virtual void DrawArenaForeground(int pcSlot, Actor pc) { }

    /// <summary>Where module errors go: Dalamud's log in the plugin, null elsewhere.</summary>
    public static Action<string>? ErrorSink;

    public void ReportError(ModuleComponent? component, string message)
        => ErrorSink?.Invoke($"[{this.GetType().Name}] [{component?.GetType().Name ?? "module"}] {message}");

    public void ReportError(string message) => this.ReportError(null, message);

    // BossmodReborn's module-level virtuals. CheckReset and ShouldPrioritizeAllEnemies are not yet called or read.
    protected virtual bool CheckPull() => this.PrimaryActor.IsTargetable && this.PrimaryActor.InCombat;

    /// <summary>
    /// Has the fight started, by the module's own <see cref="CheckPull"/>? Latches. A module loads as soon as its boss
    /// exists, so until this the AI treats the room as trash.
    /// </summary>
    public bool Pulled { get; private set; }

    private bool pullCheckBroken;

    /// <summary>
    /// Whether this module runs the AI, not trash handling: its fight has started, or the player stands in its arena
    /// (a module often loads a pack or two early). A walled fight (<see cref="Walled"/>) is only the player's if they
    /// have stood on its floor since the pull.
    /// </summary>
    public bool InCharge(WPos player)
        => this.OpenField ? this.Pulled && this.joined
            : this.InBounds(player) || this.Pulled && (!this.Walled || this.joined);

    /// <summary>
    /// A boss in the open that anybody can walk up to: an Eureka notorious monster, a hunt mark, a FATE's boss. Minerva
    /// never starts one: its module is in charge only once pulled, and only of whoever has stood on its floor since.
    /// </summary>
    public virtual bool OpenField
        => this.openField ??= this.GetType().GetCustomAttribute<ModuleInfoAttribute>()?.Group
            is ModuleGroup.EurekaNM or ModuleGroup.Hunt or ModuleGroup.Fate or ModuleGroup.ForayFATE;

    private bool? openField;

    /// <summary>
    /// Does the cast-bar guess go on drawing casts not named in this module's <c>AID</c> enum while it is in charge?
    /// For a boss fought among the zone's own mobs, such as an Eureka notorious monster.
    /// </summary>
    protected virtual bool GuessCoversOthers => false;

    /// <summary>Is this cast one the guess should draw while this module is in charge? <see cref="GuessCoversOthers"/>.</summary>
    public bool LeavesToGuess(uint action)
    {
        if (!this.GuessCoversOthers)
            return false;
        if (this.ownActions == null)
        {
            this.ownActions = [];
            var type = this.GetType();
            if (type.Assembly.GetType(type.Namespace + ".AID") is { IsEnum: true } aids)
                foreach (var v in Enum.GetValues(aids))
                    this.ownActions.Add(Convert.ToUInt32(v));
        }

        return !this.ownActions.Contains(action);
    }

    private HashSet<uint>? ownActions;

    /// <summary>A critical engagement: the game walls its floor off, and whoever is outside stays out until it ends.</summary>
    public bool Walled => this.walled ??= this.GetType().GetCustomAttribute<ModuleInfoAttribute>()?.Group == ModuleGroup.CriticalEngagement;

    private bool? walled;

    // Has the player stood on the floor since the pull? Latches, so a participant knocked to the edge stays in it.
    private bool joined;

    /// <summary>Is the player outside this walled fight while it is on? Its floor is then a wall to them.</summary>
    public bool ShutOut(WPos player) => this.Walled && this.PrimaryActor.InCombat && !this.InCharge(player);

    // A ported override that throws falls back to the boss being in combat, and is reported once.
    private bool PullCheck()
    {
        if (!this.pullCheckBroken)
        {
            try
            {
                return this.CheckPull();
            }
            catch (Exception ex)
            {
                this.pullCheckBroken = true;
                this.ReportError($"CheckPull threw ({ex.GetType().Name}: {ex.Message}); the fight now starts when the boss enters combat.");
            }
        }
        return this.PrimaryActor.InCombat;
    }

    /// <summary>Notes for the fight, added to the radar's global hints until <see cref="Pulled"/>.</summary>
    public virtual string[] PrePullHints => [];

    /// <summary>
    /// The heights of this arena's floors, lowest first, for a fight on more than one level (Shinryu Paradox). When
    /// empty, every mechanic applies to everyone.
    /// </summary>
    public virtual ReadOnlySpan<float> ArenaProjectionLayerHeights => [];

    /// <summary>The floor at this height: the nearest declared one, or null when none are.</summary>
    public int? ResolveArenaProjectionLayer(float y)
    {
        var heights = this.ArenaProjectionLayerHeights;
        if (heights.Length == 0)
            return null;

        var best = 0;
        var bestGap = MathF.Abs(y - heights[0]);
        for (var i = 1; i < heights.Length; ++i)
        {
            var gap = MathF.Abs(y - heights[i]);
            if (gap < bestGap)
            {
                bestGap = gap;
                best = i;
            }
        }

        return best;
    }

    /// <summary>An actor's floor. <inheritdoc cref="ModuleComponent.ArenaProjectionLayer"/></summary>
    public int? ResolveArenaProjectionLayer(Actor actor) => this.ResolveArenaProjectionLayer(actor.PosRot.Y);

    /// <summary>Always true, unless the arena has floors, the mechanic named one, and it asked to be kept to it.</summary>
    public bool MechanicAppliesToArenaProjectionLayer(Actor actor, int? mechanicLayer, bool? restrictToLayer)
    {
        if (restrictToLayer != true || mechanicLayer is not { } layer || this.ArenaProjectionLayerHeights.Length == 0)
            return true;
        return this.ResolveArenaProjectionLayer(actor) is not { } mine || mine == layer;
    }

    /// <summary>Is this actor on the mechanic's floor? Always, on an arena without floors.</summary>
    public bool ActorMatchesArenaProjectionLayer(Actor actor, int? mechanicLayer, bool? restrictToLayer)
        => this.MechanicAppliesToArenaProjectionLayer(actor, mechanicLayer, restrictToLayer);

    /// <summary>Are these two actors on the same floor? Always, on an arena without floors.</summary>
    public bool ActorsMatchArenaProjectionLayer(Actor first, Actor second)
        => this.ArenaProjectionLayerHeights.Length == 0
        || this.ResolveArenaProjectionLayer(first) == this.ResolveArenaProjectionLayer(second);

    /// <summary>Called every frame until the fight starts, as BossmodReborn does.</summary>
    protected virtual void UpdatePreModuleActivation() { }

    /// <summary>True when the fight has reset. Recorded, not yet acted on.</summary>
    public virtual bool CheckReset() => false;

    /// <summary>BossmodReborn's hint to target every enemy, not just the primary actor. Recorded, not yet acted on.</summary>
    public virtual bool ShouldPrioritizeAllEnemies => false;
    protected virtual void UpdateModule() { }
    protected virtual void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) { }

    /// <summary>The default draws the primary actor.</summary>
    protected virtual void DrawEnemies(int pcSlot, Actor pc)
    {
        if (!this.PrimaryActor.IsDeadOrDestroyed)
            this.Arena.ActorMarker(this.PrimaryActor.Position, this.PrimaryActor.Rotation, this.PrimaryActor.HitboxRadius, Colors.Enemy);
    }

    public void AddGlobalHints(ModuleComponent.GlobalHints hints) => this.AddGlobalHints(null, hints);

    /// <summary>Every component's global hints, and <see cref="PrePullHints"/> until the fight starts.</summary>
    public void AddGlobalHints(Actor? actor, ModuleComponent.GlobalHints hints)
    {
        if (!this.Pulled)
            foreach (var note in this.PrePullHints)
                hints.Add(note);
        for (var i = 0; i < this.components.Count; ++i)
        {
            this.components[i].AddGlobalHints(hints);
            if (actor != null)
                this.components[i].AddGlobalHints(actor, hints);
        }
    }

    public void AddHints(int slot, Actor actor, ModuleComponent.TextHints hints)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].AddHints(slot, actor, hints);
    }

    /// <summary>How far inside an Occult Crescent critical engagement's floor the dodge keeps, in yalms.</summary>
    public const float OccultCrescentBarrierMargin = 2f;

    /// <summary>
    /// How far inside <see cref="Bounds"/> the dodge keeps, in yalms. An Occult Crescent critical engagement's floor
    /// edge is a barrier that kills (Atlas Carbuncle's Topaz Ray).
    /// </summary>
    protected virtual float BarrierMargin => this.barrierMargin ??= DefaultBarrierMargin(this.GetType().GetCustomAttribute<ModuleInfoAttribute>());

    private float? barrierMargin;

    /// <summary>
    /// <see cref="OccultCrescentBarrierMargin"/> for a critical engagement in either Occult Crescent zone (duties 1018
    /// and 1093), else none.
    /// </summary>
    public static float DefaultBarrierMargin(ModuleInfoAttribute? info)
        => info is { Group: ModuleGroup.CriticalEngagement, CFCID: 1018u or 1093u } ? OccultCrescentBarrierMargin : 0f;

    private ArenaBounds? insetFrom;
    private ArenaBounds? inset;
    private ArenaBounds? spare;

    /// <summary>
    /// <see cref="Bounds"/> less <see cref="BarrierMargin"/>, and less half of it for <see cref="AIHints.SpareBounds"/>.
    /// Kept until the module swaps its floor, because the pathfinder caches its floor on the bounds object.
    /// </summary>
    private ArenaBounds DodgeBounds()
    {
        var margin = this.BarrierMargin;
        if (margin <= 0f)
            return this.Bounds;
        if (!ReferenceEquals(this.insetFrom, this.Bounds))
        {
            this.insetFrom = this.Bounds;
            this.inset = this.Bounds.Inset(margin);
            this.spare = this.Bounds.Inset(margin / 2f);
        }
        return this.inset!;
    }

    /// <summary>Fill the dodge hints from every component, for one player.</summary>
    public void BuildAIHints(int slot, Actor actor, AIHints hints, PartyRolesConfig.Assignment assignment = PartyRolesConfig.Assignment.Unassigned)
    {
        hints.Clear();
        hints.PlayerPosition = actor.Position;
        hints.Center = this.Center;
        hints.Bounds = this.DodgeBounds();
        hints.SpareBounds = this.BarrierMargin > 0f ? this.spare : null;
        this.SeedPotentialTargets(hints);
        for (var i = 0; i < this.components.Count; ++i)
        {
            var c = this.components[i];
            if (this.brokenHints.Contains(c))
                continue;
            try
            {
                c.AddAIHints(slot, actor, assignment, hints);
            }
            catch (Exception ex)
            {
                // Uncaught, this would take the whole tick with it. Reported once, then skipped.
                this.brokenHints.Add(c);
                this.ReportBrokenComponent(c, ex);
            }
        }

        // The module's own hints, after its components as BossmodReborn orders them. A throw is reported once, then off.
        if (!this.moduleHintsBroken)
        {
            try
            {
                this.CalculateModuleAIHints(slot, actor, assignment, hints);
            }
            catch (Exception ex)
            {
                this.moduleHintsBroken = true;
                this.ReportError($"CalculateModuleAIHints threw ({ex.GetType().Name}: {ex.Message}); the module's own hints are off for the rest of the encounter, its components keep running.");
            }
        }

        // The fight can outlive its primary (two bosses, both to die). With nothing ranked, nobody walked to the survivor.
        if (this.PrimaryActor.IsDeadOrDestroyed)
            hints.RankSurvivors();
    }

    private readonly HashSet<ModuleComponent> brokenHints = [];
    private bool moduleHintsBroken;

    protected virtual void ReportBrokenComponent(ModuleComponent component, Exception ex)
        => BrokenComponentReporter?.Invoke(this, component, ex);

    /// <summary>Set once by the plugin so a dropped component reaches the log.</summary>
    public static Action<ModuleBase, ModuleComponent, Exception>? BrokenComponentReporter;

    /// <summary>
    /// Fill <see cref="AIHints.PotentialTargets"/> with the hostiles present, before any component runs; without it
    /// <c>PrioritizeTargetsByOID</c> and <c>SetPriority</c> iterate nothing.
    /// </summary>
    private void SeedPotentialTargets(AIHints hints) => hints.SeedPotentialTargets(this.World.Actors);

    /// <summary>
    /// When a cast lands, or <paramref name="fallback"/> when there is none. Takes null because an actor stays in a
    /// caster list for a moment after its cast ends (Shinryu Paradox).
    /// </summary>
    public DateTime CastFinishAt(ActorCastInfo? cast, double extraDelay = 0d, DateTime fallback = default)
        => cast != null ? this.World.FutureTime(cast.RemainingTime + (float)extraDelay) : fallback;

    // Enemy lists handed out by Enemies(), kept current: modules capture one in a readonly field at construction,
    // so a snapshot would miss anything that spawns later (Treno's boulders).
    private readonly List<(uint[] OIDs, List<Actor> Actors)> trackedEnemies = [];

    public List<Actor> Enemies(uint oid) => this.Enemies([oid]);

    /// <summary>The live list for these OIDs: the same instance each time, kept in step with the world.</summary>
    public List<Actor> Enemies(uint[] oids)
    {
        for (var i = 0; i < this.trackedEnemies.Count; ++i)
            if (SameSet(this.trackedEnemies[i].OIDs, oids))
                return this.trackedEnemies[i].Actors;

        var result = new List<Actor>();
        foreach (var a in this.World.Actors)
            if (!a.IsDestroyed && Array.IndexOf(oids, a.OID) >= 0)
                result.Add(a);
        this.trackedEnemies.Add((oids, result));
        return result;
    }

    private static bool SameSet(uint[] a, uint[] b)
    {
        if (a.Length != b.Length)
            return false;
        for (var i = 0; i < a.Length; ++i)
            if (Array.IndexOf(b, a[i]) < 0)
                return false;
        return true;
    }

    private void TrackEnemy(Actor a, bool added)
    {
        for (var i = 0; i < this.trackedEnemies.Count; ++i)
        {
            var (oids, list) = this.trackedEnemies[i];
            if (Array.IndexOf(oids, a.OID) < 0)
                continue;
            if (added)
            {
                if (!list.Contains(a))
                    list.Add(a);
            }
            else
            {
                list.Remove(a);
            }
        }
    }

    /// <summary>
    /// Pass a world event to every component, containing a throw to the one that threw: these handlers run inside the
    /// world-state sync, and an uncaught exception would lose the frame.
    /// </summary>
    private void Dispatch(Action<ModuleComponent> action)
    {
        for (var i = 0; i < this.components.Count; ++i)
        {
            var component = this.components[i];
            try
            {
                action(component);
            }
            catch (Exception ex)
            {
                this.ReportError(component, $"threw handling a world event: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void OnActorCreated(Actor a)
    {
        this.TrackEnemy(a, added: true);
        this.Dispatch(c => c.OnActorCreated(a));
    }

    private void OnActorDestroyed(Actor a)
    {
        this.TrackEnemy(a, added: false);
        this.Dispatch(c => c.OnActorDestroyed(a));
    }

    // Status and tether events carry the struct by ref or in, which a lambda cannot capture. The slot holds the
    // status at fire time: the gained one after a gain, the lost one before a lose (see OpStatus).
    private void DispatchStatusGain(Actor a, int index)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].OnStatusGain(a, ref a.Statuses[index]);
    }

    private void DispatchStatusLose(Actor a, int index)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].OnStatusLose(a, ref a.Statuses[index]);
    }

    private void DispatchTethered(Actor a)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].OnTethered(a, in a.Tether);
    }

    private void DispatchUntethered(Actor a)
    {
        for (var i = 0; i < this.components.Count; ++i)
            this.components[i].OnUntethered(a, in a.Tether);
    }

    private void OnMapEffectOp(WorldState.OpMapEffect op)
    {
        this.seenMapEffects.Add((op.Index, op.State));
        this.Dispatch(c => c.OnMapEffect(op.Index, op.State));
    }

    public void Dispose()
    {
        this.subscriptions.Dispose();
        GC.SuppressFinalize(this);
    }
}
