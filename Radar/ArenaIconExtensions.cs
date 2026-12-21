using Dalamud.Interface;
using Minerva;

namespace Minerva.Radar;

/// <summary>
/// Lets a ported module pass a <see cref="FontAwesomeIcon"/> to the arena; <see cref="Arena"/> takes a <c>char</c>
/// because Minerva.Core cannot name Dalamud's enum.
/// </summary>
public static class ArenaIconExtensions
{
    public static void IconWorld(this Arena arena, WPos center, FontAwesomeIcon icon, uint color, float fontSize = 17f)
        => arena.IconWorld(center, (char)icon, color, fontSize);
}
