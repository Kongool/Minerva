namespace Minerva.Components;

/// <summary>
/// Which knockback-immunity buffs a party member is holding, and until when. Three slots because the groups
/// stack: losing one must not clear the others (Arm's Length running out under a Lost Manawall).
/// </summary>
public struct PlayerImmuneState
{
    public DateTime RoleBuffExpire;
    public DateTime JobBuffExpire;
    public DateTime DutyBuffExpire;

    public readonly bool ImmuneAt(DateTime time)
        => this.RoleBuffExpire > time || this.JobBuffExpire > time || this.DutyBuffExpire > time;
}

/// <summary>The statuses that make a knockback do nothing.</summary>
public static class ImmunityStatuses
{
    private static readonly uint[] Role = [3054u, 160u, 1209u];  // Guard (PVP), Surecast, Arm's Length
    private static readonly uint[] Job = [1722u, 1176u];         // Diamondback (BLU), Inner Strength (WAR)
    private static readonly uint[] Duty = [2345u];               // Lost Manawall (Bozja)

    /// <summary>Record a status gain or loss. <paramref name="expireAt"/> is <c>default</c> on loss.</summary>
    public static void Track(ref PlayerImmuneState state, uint sid, DateTime expireAt)
    {
        if (Array.IndexOf(Role, sid) >= 0)
            state.RoleBuffExpire = expireAt;
        else if (Array.IndexOf(Job, sid) >= 0)
            state.JobBuffExpire = expireAt;
        else if (Array.IndexOf(Duty, sid) >= 0)
            state.DutyBuffExpire = expireAt;
    }
}
