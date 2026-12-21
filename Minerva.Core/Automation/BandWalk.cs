namespace Minerva;

/// <summary>
/// Whether the character is walking back to its range band. A walk starts outside [Min, Max] but stops only within
/// a yalm of Preferred, so this remembers that one is under way and meanwhile narrows the goal to the stop window.
/// </summary>
public sealed class BandWalk
{
    /// <summary>
    /// How far outside the band a character must be before a walk may start while it is casting: steering tells
    /// the rotation not to begin the next cast. The Daedalus slidecast signal is meant to plug in here.
    /// </summary>
    public const float CastSlack = 2f;

    /// <summary>A walk back to the band is under way.</summary>
    public bool Walking { get; private set; }

    /// <summary>How far outside the band as configured, not the stop window, the character stood this frame.</summary>
    public float Excess { get; private set; }

    /// <summary>This frame's goal: the band as configured while standing still, the stop window while walking.</summary>
    public UptimeGoal Apply(UptimeGoal goal, WPos player, bool casting)
    {
        var standing = (player - goal.Target).Length();
        var (low, high) = goal.Aim;
        this.Excess = goal.ExcessRange(player);

        if (standing >= low && standing <= high)
            this.Walking = false;
        else if (this.Excess > 0f && (!casting || this.Excess > CastSlack))
            this.Walking = true;

        return this.Walking ? goal with { MinRange = low, Range = high } : goal;
    }

    /// <summary>May a walk to the band steer while the character is casting? Only when badly out of it.</summary>
    public bool MayStartDuringCast => this.Excess > CastSlack;

    /// <summary>Nothing to be in range of: forget any walk that was under way.</summary>
    public void Reset()
    {
        this.Walking = false;
        this.Excess = 0f;
    }
}
