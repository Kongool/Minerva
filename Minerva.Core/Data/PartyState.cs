namespace Minerva;

/// <summary>
/// The player's party as eight fixed slots. Trust and Duty Support NPCs hold the slots the game's party list leaves
/// empty (<see cref="SeatNpcMembers"/>); the alliance is not tracked.
/// </summary>
public sealed class PartyState
{
    public const int MaxSlots = 8;

    /// <summary>BossmodReborn's name for <see cref="MaxSlots"/>.</summary>
    public const int MaxPartySize = MaxSlots;

    /// <summary>BossmodReborn's bound for per-member arrays; the same 8 here, as only the player's party is tracked.</summary>
    public const int MaxAllies = MaxSlots;

    /// <summary>Size of a full alliance, for ported array sizes. Only the player's own eight slots are ever filled.</summary>
    public const int MaxAllianceSize = 24;

    /// <summary>
    /// The viewing player's slot when alone. In a party the list is in the server's order, so the player is often at
    /// 1-7: use <see cref="ViewerSlot"/> for the slot of a character.
    /// </summary>
    public const int PlayerSlot = 0;

    /// <summary>Limit break gauge and its size, 10000 per bar. Set by the sync each frame; not recorded.</summary>
    public int LimitBreakCur, LimitBreakMax;

    public readonly struct Member(ulong contentID, ulong instanceID)
    {
        public readonly ulong ContentID = contentID;

        /// <summary>BossmodReborn's spelling of <see cref="ContentID"/>.</summary>
        public ulong ContentId => this.ContentID;
        public readonly ulong InstanceID = instanceID;
        public bool IsValid => this.ContentID != 0 || this.InstanceID != 0;
    }

    private readonly ActorState actors;
    public readonly Member[] Slots = new Member[MaxSlots];

    /// <summary>BossmodReborn's name for <see cref="Slots"/>.</summary>
    public Member[] Members => this.Slots;

    /// <summary>Instance id of the local player (POV), set by the plugin. 0 in replays/tests.</summary>
    public ulong PlayerInstanceID;

    public PartyState(ActorState actors) => this.actors = actors;

    public readonly Event<int> Modified = new(); // slot index

    /// <summary>Indexer form, matching how ported modules reach a slot (<c>Raid[slot]</c>).</summary>
    public Actor? this[int slot] => slot >= 0 && slot < MaxSlots ? this.Actor(slot) : null;

    public Actor? Actor(int slot) => this.actors.Find(this.Slots[slot].InstanceID);

    /// <summary>The local player's actor (POV), or the first resolvable member as a fallback.</summary>
    public Actor? Player()
    {
        if (this.PlayerInstanceID != 0 && this.actors.Find(this.PlayerInstanceID) is { } pc)
            return pc;
        for (var i = 0; i < MaxSlots; ++i)
            if (this.Actor(i) is { } a)
                return a;
        return null;
    }

    /// <summary>
    /// Party members with their slot index, skipping empty, unresolved and dead slots. The exclude flags are no-ops
    /// kept for BossmodReborn ports; see <see cref="WithoutSlot"/>.
    /// </summary>
    public (int slot, Actor actor)[] WithSlot(bool includeDead = false, bool excludeAlliance = false, bool excludeNPCs = false)
    {
        var result = new List<(int, Actor)>(MaxSlots);
        for (var i = 0; i < MaxSlots; ++i)
            if (this.Actor(i) is { } a && (includeDead || !a.IsDeadOrDestroyed))
                result.Add((i, a));
        return [.. result];
    }

    /// <summary>
    /// Party member actors, skipping empty, unresolved and dead slots. The exclude flags are no-ops kept for
    /// BossmodReborn ports: only the player's own 8 slots are held, and Trust and Duty Support members stay in.
    /// </summary>
    public Actor[] WithoutSlot(bool includeDead = false, bool excludeAlliance = false, bool excludeNPCs = false)
    {
        var result = new List<Actor>(MaxSlots);
        for (var i = 0; i < MaxSlots; ++i)
            if (this.Actor(i) is { } a && (includeDead || !a.IsDeadOrDestroyed))
                result.Add(a);
        return [.. result];
    }

    /// <summary>
    /// The NPC party members (Trust and Duty Support, <see cref="ActorType.Buddy"/>) for slots 1..7 while the game's
    /// party list is empty, as BossmodReborn seats them: instance id per slot, 0 for empty. A seated member keeps
    /// its slot; a new one takes the first free.
    /// </summary>
    public static ulong[] SeatNpcMembers(ReadOnlySpan<Member> current, IReadOnlyList<ulong> npcs)
    {
        var seats = new ulong[MaxSlots - 1];
        for (var i = 1; i < MaxSlots && i < current.Length; ++i)
        {
            var id = current[i].InstanceID;
            if (id != 0 && current[i].ContentID == 0 && npcs.Contains(id))
                seats[i - 1] = id;
        }
        foreach (var id in npcs)
        {
            if (id == 0 || Array.IndexOf(seats, id) >= 0)
                continue;
            var free = Array.IndexOf(seats, 0ul);
            if (free < 0)
                break;
            seats[free] = id;
        }
        return seats;
    }

    /// <summary>Slot index of the member with the given instance id, or -1.</summary>
    public int FindSlot(ulong instanceID)
    {
        if (instanceID == 0)
            return -1;
        for (var i = 0; i < MaxSlots; ++i)
            if (this.Slots[i].InstanceID == instanceID)
                return i;
        return -1;
    }

    /// <summary>The slot to hand a module when asking on behalf of a character: its own, or 0 when it is in no slot.</summary>
    public int ViewerSlot(ulong instanceID) => Math.Max(0, this.FindSlot(instanceID));

    public List<WorldState.Operation> CompareToInitial()
    {
        List<WorldState.Operation> ops = [];
        for (var i = 0; i < MaxSlots; ++i)
            if (this.Slots[i].IsValid)
                ops.Add(new OpModify(i, this.Slots[i]));
        return ops;
    }

    public sealed class OpModify(int slot, Member member) : WorldState.Operation
    {
        public readonly int Slot = slot;
        public readonly Member Member = member;
        protected override void Exec(WorldState ws)
        {
            ws.Party.Slots[this.Slot] = this.Member;
            ws.Party.Modified.Fire(this.Slot);
        }
        public override void Write(OperationOutput o) => o.Tag("PAR ").Emit(this.Slot).Emit(this.Member.ContentID, "X").Emit(this.Member.InstanceID, "X");
    }
}
