namespace Minerva;

/// <summary>Combat role. Defaults to <see cref="None"/> until populated from the game.</summary>
public enum Role { None, Tank, Melee, Ranged, Healer }

/// <summary>Job/class id (subset used by modules). Defaults to <see cref="None"/> until populated.</summary>
public enum Class : byte
{
    None = 0,
    GLA = 1, PGL = 2, MRD = 3, LNC = 4, ARC = 5, CNJ = 6, THM = 7,
    PLD = 19, MNK = 20, WAR = 21, DRG = 22, BRD = 23, WHM = 24, BLM = 25,
    ACN = 26, SMN = 27, SCH = 28, ROG = 29, NIN = 30, MCH = 31, DRK = 32,
    AST = 33, SAM = 34, RDM = 35, BLU = 36, GNB = 37, DNC = 38,
    RPR = 39, SGE = 40, VPR = 41, PCT = 42,
    // Beastmaster (7.56), the melee limited job. Unlisted it reads as Role.None, i.e. ranged uptime.
    BST = 43,
}

/// <summary>BossmodReborn's job categories. Unlike <see cref="Role"/>, they tell physical ranged from casters.</summary>
public enum ClassCategory { Undefined, Tank, Healer, Melee, PhysRanged, Caster, Limited }

public static class ClassExtensions
{
    /// <summary>With <paramref name="allowLimited"/> off, a limited job reports as its plain category.</summary>
    public static ClassCategory GetClassCategory(this Class c, bool allowLimited = true) => c switch
    {
        Class.GLA or Class.PLD or Class.MRD or Class.WAR or Class.DRK or Class.GNB => ClassCategory.Tank,
        Class.CNJ or Class.WHM or Class.SCH or Class.AST or Class.SGE => ClassCategory.Healer,
        Class.PGL or Class.MNK or Class.LNC or Class.DRG or Class.ROG or Class.NIN or Class.SAM or Class.RPR or Class.VPR => ClassCategory.Melee,
        Class.ARC or Class.BRD or Class.MCH or Class.DNC => ClassCategory.PhysRanged,
        Class.THM or Class.BLM or Class.ACN or Class.SMN or Class.RDM or Class.PCT => ClassCategory.Caster,
        Class.BLU => allowLimited ? ClassCategory.Limited : ClassCategory.Caster,
        Class.BST => allowLimited ? ClassCategory.Limited : ClassCategory.Melee,
        _ => ClassCategory.Undefined,
    };

    public static bool IsSupport(this Class c) => c.GetClassCategory() is ClassCategory.Tank or ClassCategory.Healer;

    public static bool IsDD(this Class c) => c.GetClassCategory() is ClassCategory.Melee or ClassCategory.PhysRanged or ClassCategory.Caster;

    public static Role GetRole(this Class c) => c switch
    {
        Class.GLA or Class.PLD or Class.MRD or Class.WAR or Class.DRK or Class.GNB => Role.Tank,
        Class.CNJ or Class.WHM or Class.SCH or Class.AST or Class.SGE => Role.Healer,
        Class.PGL or Class.MNK or Class.LNC or Class.DRG or Class.ROG or Class.NIN or Class.SAM or Class.RPR or Class.VPR or Class.BST => Role.Melee,
        Class.ARC or Class.BRD or Class.MCH or Class.DNC or Class.THM or Class.BLM or Class.ACN or Class.SMN or Class.RDM or Class.PCT or Class.BLU => Role.Ranged,
        _ => Role.None,
    };
}

/// <summary>Object kind &lt;&lt; 8 | subkind, matching the game's classification.</summary>
public enum ActorType : ushort
{
    None = 0,
    Player = 0x104,
    Part = 0x201, // a piece of a boss that is a target of its own (the Decaying Gourmand's Voracious Maw)
    Pet = 0x202,
    Chocobo = 0x203,
    Enemy = 0x205,
    Buddy = 0x209,
    Helper = 0x20B, // invisible actor that casts many AOEs on the boss's behalf
    EventNpc = 0x300,
    Treasure = 0x400,
    Aetheryte = 0x500,
    GatheringPoint = 0x600,
    EventObj = 0x700,
    Mount = 0x800,
    Companion = 0x900,
    Retainer = 0xA00,
    Area = 0xB00,
    Cutscene = 0xD00,
}

/// <summary>Current/max HP and MP plus a shield value (percent of max HP).</summary>
public struct ActorHPMP(uint curHP, uint maxHP, uint shield, uint curMP, uint maxMP)
{
    public uint CurHP = curHP;
    public uint MaxHP = maxHP;
    public uint Shield = shield;
    public uint CurMP = curMP;
    public uint MaxMP = maxMP;

    public static bool operator ==(ActorHPMP a, ActorHPMP b) => a.CurHP == b.CurHP && a.MaxHP == b.MaxHP && a.Shield == b.Shield && a.CurMP == b.CurMP && a.MaxMP == b.MaxMP;
    public static bool operator !=(ActorHPMP a, ActorHPMP b) => !(a == b);
    public bool Equals(ActorHPMP other) => this == other;
    public override bool Equals(object? obj) => obj is ActorHPMP other && this == other;
    public override int GetHashCode() => HashCode.Combine(CurHP, MaxHP, Shield, CurMP, MaxMP);
}

/// <summary>A single status-effect slot on an actor. Empty slots have <see cref="ID"/> == 0.</summary>
public struct ActorStatus(uint id, ushort extra, DateTime expireAt, ulong sourceID)
{
    public uint ID = id;
    public ushort Extra = extra;
    public DateTime ExpireAt = expireAt;
    public ulong SourceID = sourceID;
}

/// <summary>A tether from this actor to <see cref="Target"/> (an instance id). An actor tethers to at most one other.</summary>
public readonly struct ActorTetherInfo(uint id, ulong target)
{
    public readonly uint ID = id;
    public readonly ulong Target = target;
}

/// <summary>Occult Crescent Knowledge Level and element. Zero outside Occult Crescent and for non-players.</summary>
public readonly record struct ActorForayInfo(byte Level, byte Element);

/// <summary>An actor's model and animation state. Bosses signal phase changes through it with no cast.</summary>
public readonly struct ActorModelState(byte modelState, byte animState1 = 0, byte animState2 = 0)
{
    public readonly byte ModelState = modelState;
    public readonly byte AnimState1 = animState1;
    public readonly byte AnimState2 = animState2;
}

/// <summary>
/// An effect the server has announced but the client has not applied yet. <paramref name="Expiration"/> is when to
/// stop believing it, since some effects never confirm (overkill damage, a heal into a full bar).
/// <paramref name="TargetIndex"/> is kept for BossmodReborn compatibility; Minerva matches on instance id.
/// </summary>
public readonly record struct PendingEffect(uint GlobalSequence, int TargetIndex, ulong SourceInstanceID, DateTime Expiration);

/// <summary>In-progress cast on an actor. Advanced each frame by <see cref="ActorState.Tick"/>.</summary>
public sealed class ActorCastInfo
{
    /// <summary>On the cast rather than the action id, as BossmodReborn's modules call it.</summary>
    public bool IsSpell() => this.Action.Type == ActionType.Spell;

    public ActionID Action;
    public ulong TargetID;
    public Angle Rotation;
    public Vector3 Location; // for area-targeted casts
    public float ElapsedTime;
    public float TotalTime;
    public bool Interruptible;

    public WPos LocXZ => new(Location.X, Location.Z);
    public float RemainingTime => this.TotalTime - this.ElapsedTime;

    /// <summary>NPC casts report their remaining time 0.3s short of when they resolve.</summary>
    public float NPCRemainingTime => this.RemainingTime + 0.3f;

    public bool IsSpell(uint aid) => this.Action == ActionID.MakeSpell(aid);

    public bool IsSpell<AID>(AID aid) where AID : Enum => this.Action == ActionID.MakeSpell(aid);

    public ActorCastInfo Clone() => (ActorCastInfo)this.MemberwiseClone();
}

/// <summary>Fires when a cast resolves (snapshots).</summary>
public sealed class ActorCastEvent(ActionID action, ulong mainTargetID, Angle rotation, Vector3 targetPos, uint globalSequence, Vector3 sourcePos = default)
{
    /// <summary>On the event rather than the action id, as BossmodReborn's modules call it.</summary>
    public bool IsSpell() => this.Action.Type == ActionType.Spell;

    /// <inheritdoc cref="IsSpell()"/>
    public bool IsSpell(uint id) => this.Action.Type == ActionType.Spell && this.Action.ID == id;

    /// <inheritdoc cref="IsSpell()"/>
    public bool IsSpell<TAID>(TAID id) where TAID : Enum => this.IsSpell((uint)(object)id);

    public readonly ActionID Action = action;
    public readonly ulong MainTargetID = mainTargetID;
    public readonly Angle Rotation = rotation;
    public readonly Vector3 TargetPos = targetPos;
    public readonly uint GlobalSequence = globalSequence;

    /// <summary>
    /// Where the caster stood when this fired: an ability that moves its caster resolves from where the dash put it
    /// (Quaqua's Rout). Zero on older recordings means unknown; fall back to the caster's tracked position.
    /// </summary>
    public readonly Vector3 SourcePos = sourcePos;

    /// <summary>Who the action hit and with what effects. Empty on older recordings means unknown, not none.</summary>
    public readonly List<Target> Targets = [];

    /// <summary>One resolved target. <see cref="Effects"/> are the game's raw 8 effect slots, undecoded.</summary>
    public readonly struct Target(ulong id, ulong[] effects)
    {
        public readonly ulong ID = id;
        public readonly ulong[] Effects = effects;

        public const int MaxEffects = 8;
    }

    public WPos TargetXZ => new(this.TargetPos.X, this.TargetPos.Z);
}

/// <summary>One entry of an actor's incoming-effect ring: an action resolved against it, with its raw effect slots.</summary>
public readonly struct ActorIncomingEffect(uint globalSequence, int targetIndex, ulong sourceInstanceID, ActionID action, ulong[] effects)
{
    public readonly uint GlobalSequence = globalSequence;
    public readonly int TargetIndex = targetIndex;
    public readonly ulong SourceInstanceID = sourceInstanceID;
    public readonly ActionID Action = action;

    /// <summary>The game's raw effect slots, undecoded — read them with <see cref="ActionEffect"/>.</summary>
    public readonly ulong[] Effects = effects ?? [];
}

/// <summary>A single entity in the world (player, enemy, helper, object).</summary>
public sealed class Actor(
    ulong instanceID, uint oid, int spawnIndex, string name, uint nameID, ActorType type,
    Vector4 posRot, float hitboxRadius = 1f, ActorHPMP hpmp = default, bool targetable = true,
    bool ally = false, ulong ownerID = default)
{
    public const int NumStatuses = 60;

    public ulong InstanceID = instanceID; // unique per-spawn id ('uuid')
    public uint OID = oid;                 // object/type id shared by all spawns of a kind
    public int SpawnIndex = spawnIndex;
    public string Name = name;
    public uint NameID = nameID;
    public ActorType Type = type;
    public ulong OwnerID = ownerID;        // for pets/dependents

    /// <summary>
    /// The map-layout id the game spawned this object under, which tells identical objects apart.
    /// Always 0: Minerva's sync does not read the layout table.
    /// </summary>
    public uint LayoutID;

    public Vector4 PosRot = posRot;        // W = rotation (0 = south, CCW)
    public Vector4 PrevPosRot = posRot;    // last frame, for speed/movement
    public float HitboxRadius = hitboxRadius;

    public ActorHPMP HPMP = hpmp;
    public bool IsTargetable = targetable;
    public bool IsAlly = ally;
    public Role Role;
    public Class Class;
    public ActorModelState ModelState;
    public ActorForayInfo ForayInfo;
    public byte EventState;
    public int Renderflags;
    public bool IsDead;
    public bool IsDestroyed;               // removed from world; object may linger via references
    public bool InCombat;

    /// <summary>The mount this actor is riding, 0 when on foot.</summary>
    public uint MountId;

    /// <summary>The game's own ring size for incoming effects.</summary>
    public const int NumIncomingEffects = 32;

    /// <summary>
    /// Actions resolved against this actor, in the game's fixed ring: slots are overwritten in place, so read an
    /// entry on the frame it matters. Empty slots have a <see cref="ActorIncomingEffect.GlobalSequence"/> of 0.
    /// </summary>
    public readonly ActorIncomingEffect[] IncomingEffects = new ActorIncomingEffect[NumIncomingEffects];

    /// <summary>Damage (negative) and healing (positive) announced against this actor, unconfirmed.</summary>
    public readonly List<PendingEffectDelta> PendingHPDifferences = [];

    /// <summary>Statuses announced against this actor, unconfirmed.</summary>
    public readonly List<PendingEffectStatusExtra> PendingStatuses = [];

    /// <summary>Statuses announced as removed but not yet gone: a dispel in flight.</summary>
    public readonly List<PendingEffectStatus> PendingDispels = [];

    /// <summary>Net unconfirmed HP change: negative if damage is inbound.</summary>
    public int PendingHPDifference
    {
        get
        {
            var sum = 0;
            for (var i = 0; i < this.PendingHPDifferences.Count; ++i)
                sum += this.PendingHPDifferences[i].Value;
            return sum;
        }
    }

    /// <summary>HP once everything announced has landed. Negative when the announced damage is lethal.</summary>
    public int PendingHPRaw => (int)this.HPMP.CurHP + this.PendingHPDifference;

    public int PendingHPClamped => Math.Clamp(this.PendingHPRaw, 0, (int)this.HPMP.MaxHP);

    /// <summary>Is this actor already dead, in effects that have not been drawn yet?</summary>
    public bool PendingDead => this.PendingHPRaw <= 1;

    /// <summary>Drop pending effects that were never confirmed. Called once per frame by the world state.</summary>
    public void PruneExpiredPendingEffects(DateTime now)
    {
        this.PendingHPDifferences.RemoveAll(e => e.Effect.Expiration <= now);
        this.PendingStatuses.RemoveAll(e => e.Effect.Expiration <= now);
        this.PendingDispels.RemoveAll(e => e.Effect.Expiration <= now);
    }

    public ulong TargetID;
    public ActorCastInfo? CastInfo;
    public ActorTetherInfo Tether;
    public ActorStatus[] Statuses = new ActorStatus[NumStatuses];

    public WPos Position => new(this.PosRot.X, this.PosRot.Z);
    public WPos PrevPosition => new(this.PrevPosRot.X, this.PrevPosRot.Z);
    public WDir LastFrameMovement => this.Position - this.PrevPosition;

    /// <summary>Last frame's movement with height and facing, so a turn or a climb alone still counts as moving.</summary>
    public Vector4 LastFrameMovementVec4 => this.PosRot - this.PrevPosRot;
    public Angle Rotation => this.PosRot.W.Radians();
    public bool IsDeadOrDestroyed => this.IsDead || this.IsDestroyed;

    /// <summary>Identical to <c>HPRatio</c>: damage in flight is not counted, so a phase gated on it fires late.</summary>
    public float PendingHPRatio => this.HPRatio;

    /// <summary>Always empty: Minerva does not predict knockbacks in flight as BossmodReborn does.</summary>
    public List<PendingEffect> PendingKnockbacks { get; } = [];
    public float HPRatio => this.HPMP.MaxHP != 0 ? (float)this.HPMP.CurHP / this.HPMP.MaxHP : 0f;

    public WDir DirectionTo(WPos other) => (other - this.Position).Normalized();
    public WDir DirectionTo(Actor other) => this.DirectionTo(other.Position);
    public Angle AngleTo(Actor other) => Angle.FromDirection(other.Position - this.Position);

    public Angle AngleTo(WPos other) => Angle.FromDirection(other - this.Position);
    public float DistanceToPoint(WPos pos) => (pos - this.Position).Length();
    public float DistanceToHitbox(Actor? other) => other == null ? float.MaxValue : (other.Position - this.Position).Length() - other.HitboxRadius - this.HitboxRadius;

    /// <summary>First matching non-empty status slot, or null.</summary>
    public ActorStatus? FindStatus(uint sid)
    {
        for (var i = 0; i < NumStatuses; ++i)
        {
            if (this.Statuses[i].ID == sid)
                return this.Statuses[i];
        }
        return null;
    }

    public ActorStatus? FindStatus<TSID>(TSID sid) where TSID : Enum => this.FindStatus((uint)(object)sid);

    /// <summary>The status, only if it expires no later than <paramref name="expireBefore"/>.</summary>
    public ActorStatus? FindStatus(uint sid, DateTime expireBefore)
        => this.FindStatus(sid) is { } s && s.ExpireAt <= expireBefore ? s : null;

    public ActorStatus? FindStatus<TSID>(TSID sid, DateTime expireBefore) where TSID : Enum
        => this.FindStatus((uint)(object)sid, expireBefore);

    public override string ToString() => $"{this.OID:X} '{this.Name}' <{this.InstanceID:X}>";
}
