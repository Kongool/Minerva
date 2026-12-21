namespace Minerva;

/// <summary>
/// One piece of encounter logic, usually one mechanic. The state machine activates it; it observes world events,
/// gives hints and draws on the radar.
/// </summary>
public abstract class ModuleComponent(ModuleBase module)
{
    /// <summary>Suggested movements. Collected for ported components, not yet drawn.</summary>
    public sealed class MovementHints : List<(WPos From, WPos To, uint Color)>
    {
        public void Add(WPos from, WPos to, uint color) => this.Add((from, to, color));
    }

    /// <summary>How much a party member matters to the viewing player. Carried for ported modules, not yet acted on.</summary>
    public enum PlayerPriority
    {
        Irrelevant,
        Normal,
        Interesting,
        Danger,
        Critical,
    }

    public readonly ModuleBase Module = module;

    /// <summary>
    /// How many times this component's mechanic has resolved. On the base because ported state machines ask any
    /// component for it (<c>comp.NumCasts &gt; 1</c>).
    /// </summary>
    public int NumCasts;

    /// <summary>How to draw a party member while this component is active. Collected, not yet acted on.</summary>
    public virtual PlayerPriority CalcPriority(int pcSlot, Actor pc, int playerSlot, Actor player, ref uint customColor)
        => PlayerPriority.Irrelevant;

    /// <summary>Survive a phase change: a lingering voidzone, a debuff that outlives its mechanic.</summary>
    public virtual bool KeepOnPhaseChange { get; set; }

    public virtual void AddMovementHints(int slot, Actor actor, MovementHints movementHints)
    {
    }

    public WorldState World => this.Module.World;

    /// <summary>
    /// The module's bounds. Not <c>Arena.Bounds</c>: <see cref="Arena"/> is null until the radar draws, and is
    /// re-seeded from the module every frame.
    /// </summary>
    public ArenaBounds Bounds
    {
        get => this.Module.Bounds;
        set => this.Module.Bounds = value;
    }

    /// <summary>The module's centre; see <see cref="Bounds"/>.</summary>
    public WPos Center
    {
        get => this.Module.Center;
        set => this.Module.Center = value;
    }

    public Arena Arena => this.Module.Arena;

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


    /// <summary>BossmodReborn's name for <see cref="Arena"/>, used in its drawing code.</summary>
    public Arena MiniArena => this.Arena;

    /// <summary>The party, under BossmodReborn's name.</summary>
    public PartyState Raid => this.Module.World.Party;

    public void ReportError(string message) => this.Module.ReportError(this, message);

    /// <summary>
    /// The party with slots, ordered by likely enmity on <paramref name="primaryTarget"/>. A guess, as Minerva has no
    /// enmity table: the boss's current target, then tanks, damage dealers, healers. Wrong during a tank swap.
    /// </summary>
    public List<(int slot, Actor actor)> RaidWithSlotByEnmity(Actor primaryTarget, bool allowGuessing = true)
    {
        if (!allowGuessing)
            return [];

        var withSlot = this.Raid.WithSlot();
        var ranked = new List<(int Key, int Slot, Actor Actor)>(withSlot.Length);
        foreach (var (slot, actor) in withSlot)
        {
            var key = primaryTarget.TargetID == actor.InstanceID
                ? 0
                : actor.Role switch
                {
                    Role.Tank => 1,
                    Role.Melee or Role.Ranged => 2,
                    Role.Healer => 3,
                    _ => 4,
                };
            ranked.Add((key, slot, actor));
        }
        ranked.Sort(static (a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Slot.CompareTo(b.Slot));

        var result = new List<(int, Actor)>(ranked.Count);
        foreach (var r in ranked)
            result.Add((r.Slot, r.Actor));
        return result;
    }

    /// <summary>As <see cref="RaidWithSlotByEnmity"/>, without the slot indices.</summary>
    public List<Actor> RaidByEnmity(Actor primaryTarget, bool allowGuessing = true)
    {
        var withSlot = this.RaidWithSlotByEnmity(primaryTarget, allowGuessing);
        var result = new List<Actor>(withSlot.Count);
        foreach (var (_, actor) in withSlot)
            result.Add(actor);
        return result;
    }

    /// <summary>Per-actor advice lines; <c>risk</c> marks danger (rendered prominently).</summary>
    public sealed class TextHints : List<(string text, bool risk)>
    {
        /// <summary>Add a line unless the same text is already there: overlapping AOEs are one instruction.</summary>
        public void Add(string text, bool risk = true)
        {
            for (var i = 0; i < this.Count; ++i)
                if (this[i].text == text)
                    return;
            this.Add((text, risk));
        }
    }

    /// <summary>Raid-wide advice lines.</summary>
    public sealed class GlobalHints : List<string>;

    public virtual void Update() { }
    public virtual void AddHints(int slot, Actor actor, TextHints hints) { }
    public virtual void AddGlobalHints(GlobalHints hints) { }

    /// <summary>BossmodReborn's current form, which takes the player. Both are called; override either.</summary>
    public virtual void AddGlobalHints(Actor actor, GlobalHints hints) { }

    /// <summary>
    /// BossmodReborn's arena projection layer: the one floor a mechanic applies to, in an arena with floors at
    /// different heights.
    /// </summary>
    public int? ArenaProjectionLayer;

    /// <inheritdoc cref="ArenaProjectionLayer"/>
    public bool? RestrictToArenaProjectionLayer;

    /// <summary>The floor at this height, or null on an arena without floors.</summary>
    protected int? ResolveArenaProjectionLayer(float y) => this.Module.ResolveArenaProjectionLayer(y);

    /// <summary>Does a mechanic on this floor apply to this actor?</summary>
    protected bool ArenaProjectionLayerApplies(Actor actor, int? mechanicLayer, bool? restrictToLayer)
        => this.Module.MechanicAppliesToArenaProjectionLayer(actor, mechanicLayer, restrictToLayer);

    /// <summary>Is this actor a participant on the mechanic's floor?</summary>
    protected bool ArenaProjectionLayerParticipantApplies(Actor actor, int? mechanicLayer, bool? restrictToLayer)
        => this.Module.ActorMatchesArenaProjectionLayer(actor, mechanicLayer, restrictToLayer);

    /// <summary>The floor to clip AI geometry to, as BossmodReborn computes it.</summary>
    protected static int? ArenaProjectionLayerForAI(int? mechanicLayer, bool? restrictToLayer)
        => restrictToLayer.HasValue ? mechanicLayer : null;


    /// <summary>Contribute danger zones for the dodge (see <see cref="AIHints"/>).</summary>
    public virtual void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) { }

    /// <summary>Draw danger zones / fills (called before the boundary).</summary>
    public virtual void DrawArenaBackground(int pcSlot, Actor pc) { }

    /// <summary>Draw actors / markers / tethers (called after the boundary).</summary>
    public virtual void DrawArenaForeground(int pcSlot, Actor pc) { }

    // world event handlers (dispatched by the module)
    public virtual void OnActorCreated(Actor actor) { }
    public virtual void OnActorDestroyed(Actor actor) { }
    public virtual void OnActorDeath(Actor actor) { }
    public virtual void OnCastStarted(Actor caster, ActorCastInfo cast) { }
    public virtual void OnCastFinished(Actor caster, ActorCastInfo cast) { }
    public virtual void OnEventCast(Actor caster, ActorCastEvent cast) { }
    // On a lose the struct still carries the lost status's details (see OpStatus).
    public virtual void OnStatusGain(Actor actor, ref ActorStatus status) { }
    public virtual void OnStatusLose(Actor actor, ref ActorStatus status) { }
    public virtual void OnTethered(Actor source, in ActorTetherInfo tether) { }
    public virtual void OnUntethered(Actor source, in ActorTetherInfo tether) { }
    public virtual void OnMapEffect(byte index, uint state) { }
    public virtual void OnEventIcon(Actor actor, uint iconID, ulong targetID) { }

    // More BossmodReborn hooks. Minerva's world sync does not raise all of them yet.
    public virtual void OnActorTargetable(Actor actor) { }
    public virtual void OnActorUntargetable(Actor actor) { }
    public virtual void OnActorRenderflagsChange(Actor actor, int renderflags) { }
    public virtual void OnEventVFX(Actor actor, uint vfxID, ulong targetID) { }
    public virtual void OnActorEState(Actor actor, ushort state) { }
    public virtual void OnActorEAnim(Actor actor, uint state) { }
    public virtual void OnActorPlayActionTimelineEvent(Actor actor, ushort id) { }

    /// <summary>
    /// Action-timeline events that arrived on one frame, for where their order is the mechanic. Minerva's sync does
    /// not raise this yet.
    /// </summary>
    public virtual void OnActorPlayActionTimelineSync(Actor actor, List<(ulong InstanceID, ushort ID)> events) { }
    public virtual void OnActorNpcYell(Actor actor, ushort id) { }
    public virtual void OnActorModelStateChange(Actor actor, byte modelState, byte animState1, byte animState2) { }
    public virtual void OnActorEventStateChange(Actor actor, byte value) { }
    public virtual void OnLegacyMapEffect(byte seq, byte param, byte[] data) { }
    public virtual void OnEventDirectorUpdate(uint updateID, uint param1, uint param2, uint param3, uint param4) { }
}
