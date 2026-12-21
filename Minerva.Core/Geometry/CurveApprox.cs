namespace Minerva;

/// <summary>
/// Approximates circles and arcs with line segments, for clipping and rendering. Ported from BossmodReborn (BSD-3;
/// see THIRD-PARTY-NOTICES.txt). Angles follow <see cref="Angle"/>'s convention.
/// </summary>
public static class CurveApprox
{
    /// <summary>Tessellation error that reads as smooth at radar scale, in yalms.</summary>
    public const float ScreenError = 0.05f;

    /// <summary>
    /// Segments needed to stay within <paramref name="maxError"/> of the true arc (from the sagitta). Rounded up to an
    /// even count so a full circle stays symmetric about both axes, and clamped to [4, 512].
    /// </summary>
    public static int CalculateCircleSegments(float radius, Angle angularLength, float maxError)
    {
        var tessAngle = 2f * MathF.Acos(1f - Math.Min(maxError / radius, 1f));
        var segments = (int)MathF.Ceiling(angularLength.Rad / tessAngle);
        segments = (segments + 1) & ~1;
        return Math.Clamp(segments, 4, 512);
    }

    /// <summary>A full circle's points, anticlockwise. Implicitly closed — the last point is not repeated.</summary>
    public static WDir[] Circle(float radius, float maxError)
    {
        var segments = CalculateCircleSegments(radius, Angle.DoublePI.Radians(), maxError);
        var step = (Angle.DoublePI / segments).Radians();
        var points = new WDir[segments];
        for (var i = 0; i < segments; ++i)
            points[i] = radius * (i * step).ToDirection();
        return points;
    }

    public static WDir[] Circle(WDir centerOffset, float radius, float maxError)
    {
        var points = Circle(radius, maxError);
        for (var i = 0; i < points.Length; ++i)
            points[i] += centerOffset;
        return points;
    }

    /// <summary>An open arc with both ends included, unlike <see cref="Circle(float, float)"/>.</summary>
    public static WDir[] CircleArc(float radius, Angle angleStart, Angle angleEnd, float maxError)
    {
        var length = angleEnd - angleStart;
        var segments = CalculateCircleSegments(radius, length.Abs(), maxError);
        var step = length / segments;
        var points = new WDir[segments + 1];
        for (var i = 0; i <= segments; ++i)
            points[i] = radius * (angleStart + (i * step)).ToDirection();
        return points;
    }

    /// <summary>A pie slice: the centre, then the arc closing back to it.</summary>
    public static WDir[] CircleSector(WDir centerOffset, float radius, Angle angleStart, Angle angleEnd, float maxError)
    {
        var arc = CircleArc(radius, angleStart, angleEnd, maxError);
        var points = new WDir[arc.Length + 1];
        points[0] = centerOffset;
        for (var i = 0; i < arc.Length; ++i)
            points[i + 1] = arc[i] + centerOffset;
        return points;
    }

    /// <summary>An annular sector — the outer arc out, the inner arc back.</summary>
    public static WDir[] DonutSector(WDir centerOffset, float innerRadius, float outerRadius, Angle angleStart, Angle angleEnd, float maxError)
    {
        var outer = CircleArc(outerRadius, angleStart, angleEnd, maxError);
        var inner = CircleArc(innerRadius, angleEnd, angleStart, maxError);
        var points = new WDir[outer.Length + inner.Length];
        for (var i = 0; i < outer.Length; ++i)
            points[i] = outer[i] + centerOffset;
        for (var i = 0; i < inner.Length; ++i)
            points[outer.Length + i] = inner[i] + centerOffset;
        return points;
    }
}
