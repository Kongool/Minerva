namespace Minerva;

/// <summary>
/// The hard-cast budget Minerva publishes (<c>Minerva.MaxCastTime</c>), cut to what the dodge will not cancel:
/// steering cancels a hardcast once this spot is in danger within its look-ahead, so a cast that would run into
/// that is refused up front.
/// </summary>
public static class CastBudget
{
    /// <summary>
    /// The smaller of the geometric budget (<see cref="AIHints.MaxCastTime"/>) and the time left before this spot
    /// enters the cancel's look-ahead, which is horizon plus clearance lead.
    /// </summary>
    /// <param name="secondsUntilDangerAtSpot"><see cref="AIHints.SecondsUntilDangerAt(WPos, System.DateTime, float)"/>
    /// for the player's spot, at the margin the cancel uses.</param>
    public static float Reconcile(float geometricBudget, float secondsUntilDangerAtSpot, float dodgeLookaheadSeconds)
    {
        // Nothing coming here at all: spelled out rather than left to float rounding.
        if (secondsUntilDangerAtSpot >= float.MaxValue)
            return geometricBudget;

        var untilCancel = System.MathF.Max(secondsUntilDangerAtSpot - dodgeLookaheadSeconds, 0f);
        return System.MathF.Min(geometricBudget, untilCancel);
    }
}
