using System.Reflection;

namespace Minerva;

/// <summary>
/// Base class for an encounter module: owns the arena geometry, the set of active
/// <see cref="ModuleComponent"/>s, and the associated state machine; subscribes to world events
/// once and fans them out to components. A concrete boss subclasses this, defines OID/AID enums and
/// component one-liners, and pairs with a <c>&lt;Name&gt;States</c> <see cref="StateMachineBuilder"/>.
/// </summary>
public abstract class ModuleBase : IDisposable
{
    public readonly WorldState World;
    public readonly Actor PrimaryActor;
    /// <summary>
    /// The party, under the name BossmodReborn modules call it.
    /// <para>They use exactly two things from it — <c>Raid.Player()</c> and <c>Raid.FindSlot(id)</c> — and
    /// between them those accounted for 34 of the compile errors in one batch of 54 ports. An alias costs
    /// nothing and makes that whole class of edit unnecessary.</para>
    /// </summary>
    public PartyState Raid => this.World.Party;

    public WPos Center;
    public ArenaBounds Bounds;

    /// <summary>See the constructor parameter of the same name.</summary>
    public readonly bool OnlyLoadIfTargetable;

    /// <summary>Set by the renderer each frame before drawing; components draw through it.</summary>
    public Arena Arena = null!;

    /// <summary>BossmodReborn's name for <see cref="Arena"/>, used in its drawing code.</summary>
    public Arena MiniArena => this.Arena;

    // --- bounds queries ---
    // Pure geometry over Bounds+Center; Arena exposes the same three, but reaching them through the
    // renderer means a null deref whenever the radar is not drawing. CheckPull, AddHints and AddAIHints
    // all run on the game tick, so that is the common case, not the edge case.

    /// <summary>Is <paramref name="p"/> inside the arena floor?</summary>
    public bool InBounds(WPos p) => this.Bounds.Contains(this.Center, p);

    /// <summary>Distance from <paramref name="origin"/> along <paramref name="dir"/> to the arena edge.</summary>
    public float IntersectRayBounds(WPos origin, WDir dir) => this.Bounds.IntersectRay(this.Center, origin, dir);

    /// <summary>The nearest in-bounds point to <paramref name="position"/> (itself, if already inside).</summary>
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

    /// <param name="onlyLoadIfTargetable">BossmodReborn holds a module back until its boss is targetable,
    /// for fights whose primary actor exists long before the encounter starts. Minerva gates activation on
    /// proximity and combat instead, so this is accepted and recorded rather than acted on — dropping it
    /// from the signature would mean editing every port that passes it.</param>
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
    /// Instantiate the paired <c>&lt;Name&gt;States</c> builder, which declares the phases and states. A module with
    /// no states starts its machine here, entering phase 0 and activating its components, as it always has; one
    /// with states starts on the pull (<see cref="Update"/>), as BossmodReborn's does, so its timeline counts from
    /// the fight.
    /// </summary>
    public void BuildStates()
    {
        // Bound by name: <ModuleClass>States. BossmodReborn instead names its states class after the FILE
        // and binds it explicitly with StatesType, which the porter drops -- so a port whose class and file
        // disagree gets no state machine, activates with no components, and looks like a coverage gap
        // rather than a broken binding. ModuleRegistry.UnboundStates() finds those; do not paper over it
        // here by scanning the assembly, which cannot be done safely outside the game.
        var statesType = this.GetType().Assembly.GetType(this.GetType().FullName + "States");
        if (statesType != null)
            this.states = (StateMachineBuilder)Activator.CreateInstance(statesType, this)!;
        // Unguarded, as it always was: a component that throws on construction fails the module's creation, and the
        // module manager tries again on a later frame, when what the component looks for may be there.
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

    /// <summary>
    /// This module, under the name a component would use for it.
    ///
    /// <para>Components reach their owner as <c>Module</c>, and the porter rewrites BossmodReborn's
    /// <c>Arena.Center</c>/<c>Arena.Bounds</c> to <c>Module.Center</c>/<c>Module.Bounds</c> to match. That
    /// rewrite is right inside a component and wrong inside a MODULE class, where the same members are
    /// already in scope and no <c>Module</c> exists — which broke 23 Occult Crescent modules at once.
    /// Making a module its own <c>Module</c> lets one spelling work in both places, rather than teaching a
    /// regex to tell a component from a module.</para>
    /// </summary>
    protected ModuleBase Module => this;

    /// <summary>Display preferences, under BossmodReborn's name for them. Static because it is a user
    /// setting, not fight state.</summary>
    public static BossModuleConfig WindowConfig => ConfigRoot.Instance.Get<BossModuleConfig>();

    /// <summary>When the current phase began; <c>default</c> before the machine starts.</summary>
    public DateTime PhaseEnteredAt => this.StateMachine.PhaseEnteredAt;

    /// <summary>Zero-based index of the phase currently running, or -1 before the machine starts.</summary>
    public int CurrentPhase => this.StateMachine.ActivePhaseIndex;

    /// <summary>The running machine, under BossmodReborn's name, so ported modules reach
    /// <c>StateMachine.ActivePhaseIndex</c> unchanged.</summary>
    public StateMachine StateMachine => field ??= new StateMachine(this);

    /// <summary>
    /// The declared states in order, or empty when the module has no states class. What
    /// <see cref="StateMachine.NextTransitionWithFlag"/> walks.
    /// </summary>
    public IReadOnlyList<StateMachineBuilder.State> Timeline => this.states?.Timeline ?? [];

    /// <summary>The module says when its fight is over: its last phase has an end condition of its own (a ported
    /// <c>Raw.Update</c> or <c>TransitionOn</c>, not just its boss dying). Such a module runs until that holds, not until
    /// its boss dies (see <see cref="ModuleLifetime"/>).</summary>
    public bool HasOwnEnd => this.states is { Phases.Count: > 0 } s && s.Phases[^1].Transition != null && !s.Phases[^1].EndsOnDeath;

    /// <summary>The end condition of <see cref="HasOwnEnd"/> has held.</summary>
    public bool Finished => this.StateMachine.Finished;

    /// <summary>True if any actor of <paramref name="oid"/> exists in the world and is targetable.</summary>
    /// <summary>Is any actor of <paramref name="oid"/> in combat? Used by CheckPull to start a module when
    /// a specific enemy engages, rather than when the player does.</summary>
    public bool IsActorInCombat(uint oid)
    {
        foreach (var a in this.World.Actors)
            if (a.OID == oid && a.InCombat && !a.IsDeadOrDestroyed)
                return true;
        return false;
    }

    /// <summary>Any actor of ANY of these types targetable — a phase that ends when whichever add spawned
    /// becomes attackable, without the states file caring which one it was.</summary>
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

    // BMR-compatible helpers used by ported modules' phase-completion predicates
    public Actor? GetActor(ulong instanceID) => this.World.Actors.Find(instanceID);

    /// <summary>
    /// The first actor of <paramref name="oid"/>, or null: BossmodReborn's <c>GetActor(uint)</c>, which ported modules
    /// call 132 times as <c>GetActor((uint)OID.X)</c>. Until 2026-09-29 only the instance-id overload above existed,
    /// so every one of those calls widened the OID to an instance id and found nothing (A13 Ark Angels' three bosses,
    /// The Will of the Moon's Daidukul). An exact <c>uint</c> match wins overload resolution, so this catches them all.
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

    /// <summary>The subset that is targetable and alive — the ones a mechanic can actually involve.</summary>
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

    // --- component management ---
    /// <summary>
    /// Activate a component by type.
    ///
    /// <para>Returns void, as BossmodReborn's does. It used to hand back the instance, which reads as
    /// strictly more useful and is not: a state machine passes this as a METHOD GROUP —
    /// <c>.OnExit(Module.ActivateComponent&lt;CurtainCall&gt;)</c> — and a method with a return value will
    /// not convert to <c>Action</c>. No call site in the tree used the returned instance; the return type
    /// bought nothing and cost the conversion every ported states file depends on.</para>
    /// </summary>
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
    /// Tell a component just activated about the world as it already is, as BossmodReborn's <c>ActivateComponent</c>
    /// does: every actor that is not a player, pet, chocobo or buddy as created, its cast in progress, whether it can
    /// be targeted, whether it is dead, its render flags and event state, its tether and its statuses. A component
    /// only ever hears about changes, so without this anything already there when it starts is not there for it.
    /// <para>Iambe, 2026-10-19: Burst learns its Winsome Seeds from <c>OnActorCreated</c>. Four of the eight were up
    /// before the module was, and live the component never knew them; it drew nothing for their Bursts, and Korha and
    /// Saar stood in two of them, Saar casting. A replay hid it, because the replay builds the module partway through
    /// the opening snapshot of actors, and the rest of the snapshot then arrives as new.</para>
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

    /// <summary>Remove every component <paramref name="condition"/> picks: what a phase change does to those that
    /// do not keep across one.</summary>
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

    // --- per-frame ---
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
            // Before the machine, unlike BossmodReborn: modules find their actors here, and a phase that ends when one
            // dies reads it. Another Mount Rokkon's first trash pack ended on its first frame because its Raiko was
            // still null -- found here, which nothing called until 2026-10-17 (64 modules override it).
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

    /// <summary>Module-level foreground drawing, on top of every component's. Ported modules use this for
    /// per-fight overlays a component would not own — tower markers, tethers drawn from the boss.</summary>
    protected virtual void DrawArenaForeground(int pcSlot, Actor pc) { }

    /// <summary>
    /// Where module errors go. Set once by the plugin to Dalamud's log; left null everywhere else, which is
    /// what the offline validator and the tests want.
    /// </summary>
    public static Action<string>? ErrorSink;

    /// <summary>
    /// A module or component noticed its own state does not make sense — an actor it was tracking vanished,
    /// a cast arrived it could not place. Ported modules call this constantly and it is worth keeping: it is
    /// how a fight tells you its assumptions were wrong, rather than silently drawing the wrong zone.
    /// </summary>
    public void ReportError(ModuleComponent? component, string message)
        => ErrorSink?.Invoke($"[{this.GetType().Name}] [{component?.GetType().Name ?? "module"}] {message}");

    public void ReportError(string message) => this.ReportError(null, message);

    // module-level virtuals BMR's BossModule exposes, so ported modules that override them compile.
    // CalculateModuleAIHints is called from BuildAIHints (2026-09-28), CheckPull from Update (2026-09-30), UpdateModule
    // from Update once the machine runs (2026-10-17); Minerva does not yet call CheckReset, nor read
    // ShouldPrioritizeAllEnemies (tracked). They are declared rather than deleted because a ported module overriding
    // one is recording something real about the fight.
    protected virtual bool CheckPull() => this.PrimaryActor.IsTargetable && this.PrimaryActor.InCombat;

    /// <summary>
    /// Has this module's fight started? BossmodReborn's rule: the module's own <see cref="CheckPull"/>, by default "the
    /// boss is targetable and in combat"; 177 ports say more, most often "and the player is inside the arena" or "any of
    /// these trash is in combat". Latches. A module is loaded as soon as its boss exists, so until this the AI treats
    /// the room as trash (the user, 2026-09-30: "once the module loads ai wont dodge trash aoes").
    /// </summary>
    public bool Pulled { get; private set; }

    private bool pullCheckBroken;

    /// <summary>
    /// Whether this module runs the AI rather than trash handling: its fight has started, or the player stands in its
    /// arena. A module loads as soon as its boss exists, often a pack or two early (The Ghimlyt Dark, 2026-09-30: two
    /// packs before the Magitek Colossus, "no safe spot" because not in its arena). The arena half keeps Occult
    /// Crescent's critical engagements, whose own pull test can wait on the player being inside.
    /// <para>A walled fight (<see cref="Walled"/>) is only the player's if they have stood on its floor since the pull:
    /// someone outside the wall is not in it, however close they stand. Four Occult Crescent ports pull within 30y of
    /// a 25y floor, which a toon shut out and pressed against the wall can pass.</para>
    /// </summary>
    public bool InCharge(WPos player)
        => this.OpenField ? this.Pulled && this.joined
            : this.InBounds(player) || this.Pulled && (!this.Walled || this.joined);

    /// <summary>
    /// A boss out in the open that anybody can walk up to: an Eureka notorious monster, a hunt mark, a FATE's boss.
    /// <para>Minerva never starts one, and it is nobody's fight until somebody has (the user, 2026-12-09: "I don't want
    /// to go running in and starting them ... don't want to engage a mob unless it's already been pulled. Which then I
    /// can walk in"; hunt trains mind an early pull). So its module is not in charge before the pull, however near the
    /// player stands: the field's own handling runs, in which an idle mob is nothing to attack. Once pulled it is in
    /// charge of whoever has stood on its floor since -- the FATE's circle, or 30y round the boss -- and of nobody
    /// else, so nobody is walked onto that floor from outside it.</para>
    /// <para>Lesath, 2026-12-08: in charge of everybody once pulled, its module sent four toons 1186y away walking to
    /// its floor (the dodge's rule for standing off it), and two died on the way.</para>
    /// </summary>
    public virtual bool OpenField
        => this.openField ??= this.GetType().GetCustomAttribute<ModuleInfoAttribute>()?.Group
            is ModuleGroup.EurekaNM or ModuleGroup.Hunt or ModuleGroup.Fate or ModuleGroup.ForayFATE;

    private bool? openField;

    /// <summary>
    /// Does the cast-bar guess go on drawing the casts this module does not know while it is in charge?
    /// <para>A module in charge turns the guess off. That is right in a room and wrong in a field: an Eureka notorious
    /// monster is fought among the zone's own mobs, which wander in and cast, and its module is written from the few
    /// pulls recorded, some of them seconds long (the reason Pagos and Pyros had corrections instead of modules until
    /// 2026-12-10). A module that asks for this leaves to the guess every action not named in the <c>AID</c> enum
    /// beside it: the field's mobs, and whatever its own boss did in no recording. Asked for per module, because a
    /// ported module may draw a cast its enum does not name.</para>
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

    /// <summary>
    /// A critical engagement. When it starts, the game walls its floor off: whoever is in its circle is in the fight,
    /// whoever is not stays outside until it ends. Quarried Away, 2026-10-03: Korha and Saar were 27.2y and 27.5y
    /// from the centre of a 27y circle when the screen faded, and were put outside.
    /// </summary>
    public bool Walled => this.walled ??= this.GetType().GetCustomAttribute<ModuleInfoAttribute>()?.Group == ModuleGroup.CriticalEngagement;

    private bool? walled;

    // Has the player stood on the floor since the pull? Latches, so a participant knocked to the edge stays in it.
    private bool joined;

    /// <summary>
    /// Is the player outside this walled fight while it is on? Then its floor is a wall to them, and nothing on it can
    /// be reached. Saar, Quarried Away: the dodge chose spots inside, and she slid along the wall trying to get to them.
    /// </summary>
    public bool ShutOut(WPos player) => this.Walled && this.PrimaryActor.InCombat && !this.InCharge(player);

    // A ported override that throws falls back to the old test, the boss in combat, and is reported once.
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

    /// <summary>
    /// Notes for the fight, shown before the pull. BossmodReborn (2026-09) renders these in a window of their
    /// own; Minerva adds them to the radar's global hints until <see cref="Pulled"/>.
    /// </summary>
    public virtual string[] PrePullHints => [];

    /// <summary>
    /// The heights of this arena's floors, lowest first, for a fight played on more than one level.
    ///
    /// <para>Empty for almost every module, and everything below then behaves as it always did: every
    /// mechanic applies to everyone and an actor's floor resolves to null. A module that declares heights
    /// gets the separation instead -- Shinryu Paradox casts the same pattern on both levels at once, and
    /// drawing both to everybody puts one floor's lines on top of the other's.</para>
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

    /// <summary>
    /// Does a mechanic on this floor apply to this actor? Always, unless the arena has floors, the
    /// mechanic named one, and it asked to be kept to it.
    /// </summary>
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

    /// <summary>Called every frame until the fight starts, as BossmodReborn does. Ported modules use it to
    /// find actors they draw or hint from before anything has been cast.</summary>
    protected virtual void UpdatePreModuleActivation() { }

    /// <summary>True when the fight has reset (wipe, or the player left the arena) and the module should
    /// stand down. Recorded, not yet acted on.</summary>
    public virtual bool CheckReset() => false;

    /// <summary>BMR AI hint: treat every enemy as a target rather than just the primary actor. Recorded,
    /// not yet acted on — Minerva's enemy priority comes from components.</summary>
    public virtual bool ShouldPrioritizeAllEnemies => false;
    protected virtual void UpdateModule() { }
    protected virtual void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) { }

    /// <summary>Draw the boss + tracked objects. Override to customise; default draws the primary actor.</summary>
    protected virtual void DrawEnemies(int pcSlot, Actor pc)
    {
        if (!this.PrimaryActor.IsDeadOrDestroyed)
            this.Arena.ActorMarker(this.PrimaryActor.Position, this.PrimaryActor.Rotation, this.PrimaryActor.HitboxRadius, Colors.Enemy);
    }

    public void AddGlobalHints(ModuleComponent.GlobalHints hints) => this.AddGlobalHints(null, hints);

    /// <summary>Global hints from every component, through both of BossmodReborn's signatures, and this
    /// module's <see cref="PrePullHints"/> until the fight starts.</summary>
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
    /// How far inside <see cref="Bounds"/> the dodge keeps, in yalms. The radar still draws <see cref="Bounds"/>.
    ///
    /// <para>Every Occult Crescent critical engagement is walled by a barrier that kills, and a module's floor is the
    /// barrier itself, so the dodge parked people on it with nothing to spare. Atlas Carbuncle, 2026-09-26: a Topaz Ray
    /// dodge sent Saar to 0.3y inside the 20y square, the nearest clear cell, and he stopped at 19.5. Appalling Behavior
    /// and Phantom Necromancer had already been given 18-yalm floors inside their 20 for the same reason, one module at
    /// a time; this is the same two yalms for all of them, and it follows a module that swaps its floor mid-fight.</para>
    /// </summary>
    protected virtual float BarrierMargin => this.barrierMargin ??= DefaultBarrierMargin(this.GetType().GetCustomAttribute<ModuleInfoAttribute>());

    private float? barrierMargin;

    /// <summary>The margin a module gets from what it is: <see cref="OccultCrescentBarrierMargin"/> for a critical
    /// engagement in either Occult Crescent zone (duties 1018 and 1093), none for anything else.</summary>
    public static float DefaultBarrierMargin(ModuleInfoAttribute? info)
        => info is { Group: ModuleGroup.CriticalEngagement, CFCID: 1018u or 1093u } ? OccultCrescentBarrierMargin : 0f;

    private ArenaBounds? insetFrom;
    private ArenaBounds? inset;
    private ArenaBounds? spare;

    /// <summary><see cref="Bounds"/> less <see cref="BarrierMargin"/>, and less half of it for <see cref="AIHints.SpareBounds"/>.
    /// Kept until the module swaps its floor: the pathfinder caches its rasterised floor on the bounds object, and a
    /// fresh one each frame would throw that away.</summary>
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

    /// <summary>Populate the auto-dodge hints from every component, for the given player. The party
    /// role <paramref name="assignment"/> is passed through to components (Unassigned by default, since
    /// Minerva has no role-config UI yet).</summary>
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
                // A component that throws here used to take the whole tick with it, so the dodge went blind
                // for the rest of the fight and the radar with it -- twice in one evening (Shinryu Paradox
                // and Forbidden Folios, 2026-09-06). One broken component is a lost mechanic; the other
                // fifteen are the difference between a hard pull and a wipe. Reported once, then skipped.
                this.brokenHints.Add(c);
                this.ReportBrokenComponent(c, ex);
            }
        }

        // The module's own hints, after its components as BossmodReborn orders them. 262 of the 263 ported overrides
        // rank targets -- "kill the adds first" -- and nothing called this until 2026-09-28 (His Forgotten Home: the
        // Softshells were never put ahead of the Slickshell Captain). Contained like a component: reported once, then off.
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

    /// <summary>Says a component was dropped. Overridable so the plugin can log it; the default is silent
    /// because Minerva.Core has no logger of its own.</summary>
    protected virtual void ReportBrokenComponent(ModuleComponent component, Exception ex)
        => BrokenComponentReporter?.Invoke(this, component, ex);

    /// <summary>Set once by the plugin so a dropped component reaches the log.</summary>
    public static Action<ModuleBase, ModuleComponent, Exception>? BrokenComponentReporter;

    /// <summary>
    /// Fill <see cref="AIHints.PotentialTargets"/> with the hostiles present, so that modules have
    /// something to prioritise.
    ///
    /// <para>Without this the list is empty every frame and <c>PrioritizeTargetsByOID</c>,
    /// <c>SetPriority</c> and friends iterate nothing — 40 modules were declaring "kill the adds first",
    /// "this one is invincible", "interrupt that cast" into a void. Nothing errored; the advice simply did
    /// not exist. Seeding here rather than in each component means a module states its priorities against
    /// the same list every frame, before any component runs.</para>
    ///
    /// <para>Helpers are excluded: they are the invisible actors that cast AOEs on the boss's behalf, and
    /// telling a rotation to attack one is telling it to attack nothing.</para>
    /// </summary>
    private void SeedPotentialTargets(AIHints hints) => hints.SeedPotentialTargets(this.World.Actors);

    // --- helpers used by components/modules ---
    /// <summary>When a cast lands; <paramref name="fallback"/> (default, which reads as "already active")
    /// when there is no cast to time from. Null-tolerant like BossmodReborn's: 28 ported components hand
    /// over an actor's <c>CastInfo</c> straight from a caster list, and the actor keeps its place in that
    /// list for a moment after its cast ends. Shinryu Paradox, 2026-09-06: that moment was a null here,
    /// which took the radar draw and the whole AI tick down for the rest of the fight.</summary>
    public DateTime CastFinishAt(ActorCastInfo? cast, double extraDelay = 0d, DateTime fallback = default)
        => cast != null ? this.World.FutureTime(cast.RemainingTime + (float)extraDelay) : fallback;

    // returns a List (matching BMR) so callers can use .Count / indexing
    // Enemy lists handed out by Enemies(), kept current for the module's lifetime. Modules follow BMR's
    // idiom of capturing one in a readonly field at construction — `readonly List<Actor> rocks =
    // module.Enemies([...])` — so a plain snapshot silently freezes at activation: anything that spawns
    // after that moment never appears, and the module quietly works from a short list forever. On Treno
    // that meant nine of thirteen boulders cast a line-of-sight shadow and the rest looked like cover
    // the radar refused to mark safe.
    private readonly List<(uint[] OIDs, List<Actor> Actors)> trackedEnemies = [];

    public List<Actor> Enemies(uint oid) => this.Enemies([oid]);

    /// <summary>
    /// Live list of the actors matching these OIDs. The same list instance is returned for the same set of
    /// OIDs and the framework keeps it in step with the world, so callers can hold on to it.
    /// </summary>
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
    /// Fan a world event out to every component, containing a throw to the one component that threw.
    ///
    /// <para>Without this, one bad component takes the whole frame down with it. These handlers run inside
    /// the world-state sync, so an exception unwinds past the remaining components, past the rest of the
    /// module, and out of the sync tick — losing actor updates, the AI solve and any recording in progress
    /// for that frame. A single mistake in one fight's module should not stop Minerva mirroring the game.</para>
    ///
    /// <para>The error is reported rather than swallowed: it goes to <see cref="ErrorSink"/> with the
    /// component's name, so it shows up in the log as a specific component misbehaving instead of as a
    /// mechanic that quietly stopped working.</para>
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

    // status/tether events carry the struct by ref/in (matching BMR), which can't be captured in a
    // lambda, so these fan out directly. The status slot holds the relevant status at fire time (the
    // gained status after a gain; the still-present lost status before a lose — see OpStatus).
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
