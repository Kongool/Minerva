namespace Minerva;

/// <summary>
/// Actions every job shares: role actions, Sprint and a few duty actions, only those ported modules name.
/// Ported from BossmodReborn's <c>ClassShared</c> (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public static class ClassShared
{
    public enum AID : uint
    {
        None = 0,
        Sprint = 3,
        SmokeScreen = 7816,

        // Tank
        Rampart = 7531,
        Provoke = 7533,
        Reprisal = 7535,
        ArmsLength = 7548,
        LowBlow = 7540,

        // Melee
        Feint = 7549,
        LegSweep = 7863,

        // Physical ranged
        LegGraze = 7554,

        // Caster / healer
        Addle = 7560,
        Surecast = 7559,
        Esuna = 7568,
        Repose = 16560,

        // Duty actions
        MagitekPulse = 7962,
        Vril = 9345,
        Shatterstone = 9823,
    }
}
