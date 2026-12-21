namespace Minerva;

/// <summary>How finished/trustworthy a module is.</summary>
public enum ModuleMaturity
{
    WIP,        // under construction — do not trust
    Verified,   // tested end-to-end in an actual duty
}

/// <summary>
/// What kind of content a module belongs to, and so which sheet its ids are rows of. Every Occult Crescent module
/// reports the same ContentFinderCondition, so this is what tells a critical engagement from a FATE.
/// </summary>
public enum ModuleGroup
{
    /// <summary>Group id is a ContentFinderCondition row — ordinary instanced duties.</summary>
    CFC,

    /// <summary>Group id is a ContentFinderCondition row, name id is a <b>DynamicEvent</b> row.</summary>
    CriticalEngagement,

    /// <summary>Group id and name id are <b>Fate</b> rows.</summary>
    ForayFATE,

    /// <summary>An open-world FATE outside a foray zone. Ids are Fate rows.</summary>
    Fate,

    /// <summary>Group id is a HuntRank.</summary>
    Hunt,

    /// <summary>Group id is a Quest row.</summary>
    Quest,

    TheForkedTowerBlood,
    TheForkedTowerMagic,

    /// <summary>An Unreal trial that has rotated out of the game; the rotation brings them back.</summary>
    RemovedUnreal,
    BaldesionArsenal,
    CastrumLacusLitore,
    TheDalriada,
    BozjaDuel,
    EurekaNM,
    MaskedCarnivale,
    GoldSaucer,
    Other,
}

/// <summary>
/// Marks a <see cref="ModuleBase"/> subclass as an encounter module, with the keys the registry matches against
/// the game.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ModuleInfoAttribute : Attribute
{
    public ModuleGroup Group { get; set; } = ModuleGroup.CFC;

    /// <summary>The id within <see cref="Group"/>'s own space, when that is not the CFC.</summary>
    public uint GroupID { get; set; }

    /// <summary>Content Finder Condition id of the duty this module belongs to.</summary>
    public uint CFCID { get; set; }

    /// <summary>Primary/boss actor OID that triggers this module (0 = infer from an <c>OID.Boss</c> enum member).</summary>
    public uint PrimaryActorOID { get; set; }

    /// <summary>BNpcName row id (for display).</summary>
    public uint NameID { get; set; }

    /// <summary>Keep false where the primary actor can die before the fight is over (several forms or bosses).</summary>
    public bool PrimaryActorDeathEndsEncounter { get; set; }

    public ModuleMaturity Maturity { get; set; } = ModuleMaturity.WIP;
    public string Contributors { get; set; } = "";
}
