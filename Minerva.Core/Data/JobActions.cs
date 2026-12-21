namespace Minerva;

// Job actions boss modules name, shaped like ClassShared so a ported module's `WAR.AID.Vengeance` compiles unchanged.
// Minerva presses nothing; only the ids ported modules reference are here.

/// <summary>Warrior. Shared actions are aliased, as in BossmodReborn, so either name reaches them.</summary>
public static class WAR
{
    public enum AID : uint
    {
        None = 0,
        ThrillOfBattle = 40,
        Holmgang = 43,
        Vengeance = 44,
        Rampart = (uint)ClassShared.AID.Rampart,
        Reprisal = (uint)ClassShared.AID.Reprisal,
    }
}

/// <summary>Paladin.</summary>
public static class PLD
{
    public enum AID : uint
    {
        None = 0,
        Sentinel = 17,
        HallowedGround = 30,
        Sheltron = 3542,
    }
}

/// <summary>White Mage.</summary>
public static class WHM
{
    public enum AID : uint
    {
        None = 0,
        Cure = 120,
        Repose = (uint)ClassShared.AID.Repose,
    }
}

/// <summary>Dragoon.</summary>
public static class DRG
{
    public enum AID : uint
    {
        None = 0,
        ElusiveJump = 94,
    }
}

/// <summary>Dancer.</summary>
public static class DNC
{
    public enum AID : uint
    {
        None = 0,
        DoubleStandardFinish = 16192,
        StandardStep = 15997,
        ClosedPosition = 16006,
    }

    public enum SID : uint
    {
        None = 0,
        ClosedPosition = 1823,
    }
}

/// <summary>Bard.</summary>
public static class BRD
{
    public enum AID : uint
    {
        None = 0,
        WardensPaean = 3561,
    }
}

// The jobs below are for quest battle scripts (Minerva.QuestBattle): only what the scripts name.

/// <summary>Scholar.</summary>
public static class SCH
{
    public enum AID : uint
    {
        None = 0,
        Physick = 190,
    }
}

/// <summary>Reaper.</summary>
public static class RPR
{
    public enum AID : uint
    {
        None = 0,
        Guillotine = 24384,
    }

    public enum SID : uint
    {
        None = 0,
        SoulReaver = 2587,
    }
}

/// <summary>Sage.</summary>
public static class SGE
{
    public enum AID : uint
    {
        None = 0,
        Diagnosis = 24284,
        Eukrasia = 24290,
        EukrasianDiagnosis = 24291,
    }

    public enum SID : uint
    {
        None = 0,
        Eukrasia = 2606,
        EukrasianDiagnosis = 2607,
    }
}

/// <summary>Astrologian.</summary>
public static class AST
{
    public enum AID : uint
    {
        None = 0,
        AspectedBenefic = 3595,
        BeneficII = 3610,
    }

    public enum SID : uint
    {
        None = 0,
        AspectedBenefic = 835,
    }
}

/// <summary>Ninja.</summary>
public static class NIN
{
    public enum AID : uint
    {
        None = 0,
        Hide = 2245,
    }

    public enum SID : uint
    {
        None = 0,
        Hidden = 614,
    }
}
