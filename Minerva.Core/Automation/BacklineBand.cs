namespace Minerva;

/// <summary>
/// Which band the backline keeps: by class in a boss fight, since one shared band walks everyone in and out on
/// every dash; none on trash, where a band runs casters into walls and corridors as the tank drags packs together.
/// </summary>
public static class BacklineBand
{
    /// <summary>The band for a backline character: by class in a boss fight, reach only otherwise.</summary>
    public static RangeBand For(ClassCategory category, bool bossFight, RangeBand healer, RangeBand caster, RangeBand physRanged)
        => !bossFight
            ? RangeBand.TrashReach
            : category switch
            {
                ClassCategory.Healer => healer,
                ClassCategory.PhysRanged => physRanged,
                _ => caster,
            };
}

/// <summary>
/// Has the target stopped moving long enough to judge the band against it? A walk does not start until a dashing
/// boss has stood still for <see cref="SettleSeconds"/>; one under way carries on, and danger dodges never wait.
/// </summary>
public sealed class TargetSettle
{
    /// <summary>The boss counts as still while it stays within this of where it stopped.</summary>
    public const float MovedYalms = 0.5f;

    /// <summary>How long it must stay still.</summary>
    public const double SettleSeconds = 1.0;

    private ulong targetId;
    private WPos anchor;
    private System.DateTime stillSince;
    private bool seen;

    /// <summary>Note the target this frame; true once it has held still for <see cref="SettleSeconds"/>.
    /// A new target counts as settled: nothing has been seen dashing.</summary>
    public bool Settled(ulong id, WPos position, System.DateTime now)
    {
        if (!this.seen || id != this.targetId)
        {
            this.seen = true;
            this.targetId = id;
            this.anchor = position;
            this.stillSince = now.AddSeconds(-SettleSeconds);
            return true;
        }

        if ((position - this.anchor).LengthSq() > MovedYalms * MovedYalms)
        {
            this.anchor = position;
            this.stillSince = now;
        }

        return (now - this.stillSince).TotalSeconds >= SettleSeconds;
    }
}
