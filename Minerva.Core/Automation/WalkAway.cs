using System;

namespace Minerva;

/// <summary>
/// Notices a walk that takes the character away from its target, once per walk, so the log says why. A short break
/// in it is the same walk.
/// </summary>
public sealed class WalkAway
{
    /// <summary>Headings this far off the line to the target count, as a cosine: about 105 degrees, past a sidestep.</summary>
    public const float AwayCosine = -0.25f;

    /// <summary>A walk ends once nothing has led away for this long.</summary>
    public const double EndSeconds = 1d;

    private DateTime lastAway;

    /// <summary>Note this frame; true on the first frame of a walk away. <paramref name="aim"/> is the next point walked to.</summary>
    public bool Observe(WPos from, WPos aim, WPos target, DateTime now)
    {
        var heading = aim - from;
        var toTarget = target - from;
        var lengths = heading.Length() * toTarget.Length();
        if (lengths < 0.01f || heading.Dot(toTarget) > AwayCosine * lengths)
            return false;
        var started = (now - this.lastAway).TotalSeconds > EndSeconds;
        this.lastAway = now;
        return started;
    }
}
