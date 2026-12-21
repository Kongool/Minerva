namespace Minerva;

/// <summary>
/// When a running module is over, and when it gives way to another. A module whose last phase has its own end
/// condition runs until that holds, not until its boss dies (Hope on the Waves lasts the whole duty), so it gives
/// way when another module's boss turns up alive: Minerva runs one module at a time.
/// </summary>
public static class ModuleLifetime
{
    public static bool Ended(bool finished, bool leftDuty, bool hasOwnEnd, bool primaryDestroyed, bool primaryDeathEndsIt)
        => finished || leftDuty || (!hasOwnEnd && (primaryDestroyed || primaryDeathEndsIt));

    /// <summary>A module still running past its boss may give way to another module whose boss turns up.</summary>
    public static bool MayGiveWay(bool hasOwnEnd, bool primaryDead, bool primaryDestroyed)
        => hasOwnEnd && (primaryDead || primaryDestroyed);

    /// <summary>
    /// Has the player left where this module was loaded? A module loaded outside any duty (a hunt mark, a world FATE)
    /// ends on entering one or on changing zone.
    /// </summary>
    public static bool LeftDuty(uint loadedCFC, uint loadedZone, uint cfc, uint zone)
        => loadedCFC != 0 ? cfc == 0 : cfc != 0 || zone != loadedZone;

    /// <summary>How near a boss the whole zone can see has to be before its module loads.</summary>
    public const float ReachYalms = 100f;

    /// <summary>How far from such a boss its module is dropped; past <see cref="ReachYalms"/> so it does not load and drop by turns.</summary>
    public const float LetGoYalms = 120f;

    /// <summary>
    /// Is this boss near enough for its module to load? Eureka shows a notorious monster to the whole zone (Lesath, a
    /// thousand yalms away), and Minerva runs one module, so a far one would block any other. False with no player.
    /// </summary>
    public static bool InReach(ModuleGroup group, WPos boss, WPos? player, float reach)
        => group != ModuleGroup.EurekaNM || player is { } p && (boss - p).LengthSq() <= reach * reach;
}
