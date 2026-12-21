namespace Minerva.Generation;

/// <summary>
/// Turns an Action row's <c>CastType</c> into a shape. The numbering is undocumented: the table is copied from
/// BossmodReborn's <c>AIHintsBuilder.GuessShape</c>.
/// </summary>
public static class CastTypeShapes
{
    /// <summary>Fallback when a cone's omen does not name its angle. Total 90 degrees.</summary>
    public const float DefaultConeHalfAngleDeg = 45f;

    /// <summary>
    /// A donut's inner radius is in no sheet, so it is estimated and flagged for review. It errs small: too large
    /// paints lethal ground as safe (Orthochimera's Dragon's Voice, 30y, has a hole of at most 9.9).
    /// </summary>
    public const float DonutInnerFraction = 0.25f;

    /// <summary>The estimated hole never grows past this, whatever the outer radius.</summary>
    public const float DonutInnerMax = 8f;

    /// <summary>The estimated inner radius of a donut whose outer radius is <paramref name="effectRange"/>.</summary>
    public static float DonutInner(float effectRange)
        => MathF.Round(MathF.Min(effectRange * DonutInnerFraction, DonutInnerMax));

    /// <param name="omenPath">The action's Omen row path, which encodes a cone's angle by name
    /// (<c>gl_fan120_1bf</c> = 120 degrees total). Null or unparseable falls back and flags review.</param>
    public static ShapeHint Resolve(byte castType, float effectRange, float xAxisModifier, string? omenPath)
    {
        var halfWidth = xAxisModifier / 2f;
        return castType switch
        {
            1 => new ShapeHint(ShapeKind.SingleTarget),
            2 => new ShapeHint(ShapeKind.Circle, Radius: effectRange),

            // A circle that starts at the caster's edge: 6 on the sheet is 6 + R (Gardenkeeper's Neck Splinter, 6 + 2.55).
            5 => new ShapeHint(ShapeKind.Circle, Radius: effectRange, FromCasterEdge: true),

            // BossmodReborn leaves 6 as "custom shapes"; a circle is the common case, so it is guessed and flagged.
            6 => new ShapeHint(ShapeKind.Circle, Radius: effectRange, NeedsReview: true),

            7 => new ShapeHint(ShapeKind.Circle, Radius: effectRange),   // ground-targeted circle, NOT a rect
            3 or 13 => Cone(effectRange, omenPath),
            4 or 12 => new ShapeHint(ShapeKind.Rect, Radius: effectRange, HalfWidth: halfWidth),

            // a charge's length is how far the caster travels, so there is no radius to give here
            8 => new ShapeHint(ShapeKind.Charge, HalfWidth: halfWidth, NeedsReview: true),

            10 => new ShapeHint(ShapeKind.Donut, Radius: effectRange,
                InnerRadius: DonutInner(effectRange), NeedsReview: true),
            11 => new ShapeHint(ShapeKind.Cross, Radius: effectRange, HalfWidth: halfWidth, NeedsReview: true),
            _ => ShapeHint.Unknown,
        };
    }

    private static ShapeHint Cone(float range, string? omenPath)
        => omenPath != null && OmenPath.ConeHalfAngleDeg(omenPath) is { } halfAngle
            ? new ShapeHint(ShapeKind.Cone, Radius: range, HalfAngleDeg: halfAngle)
            : new ShapeHint(ShapeKind.Cone, Radius: range, HalfAngleDeg: DefaultConeHalfAngleDeg, NeedsReview: true);
}
