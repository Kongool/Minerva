using System;
using System.Text.RegularExpressions;

namespace Minerva.Generation;

/// <summary>
/// Reads a cone's angle from an Omen row's VFX path: the Action sheet does not carry it, but the omen's filename
/// does (<c>gl_fan120_1bf</c> is a 120-degree cone).
/// </summary>
public static partial class OmenPath
{
    // Two or three digits (fan060, fan54). Boss omens numbered fan01, fan02 carry a sequence index, not an angle.
    [GeneratedRegex(@"fan(\d{2,3})", RegexOptions.IgnoreCase)]
    private static partial Regex FanAngle();

    private const int MinAngleDeg = 10;
    private const int MaxAngleDeg = 360;

    /// <summary>
    /// Half-angle in degrees (the filename carries the total), or null when the path names none.
    /// </summary>
    public static float? ConeHalfAngleDeg(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var m = FanAngle().Match(path);
        return m.Success && int.TryParse(m.Groups[1].ValueSpan, out var total) && total is >= MinAngleDeg and <= MaxAngleDeg
            ? total / 2f
            : null;
    }
}
