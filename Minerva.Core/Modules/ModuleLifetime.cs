namespace Minerva;

/// <summary>
/// When a running module is over, and when it gives way to another.
///
/// <para>A module that says when its fight ends -- its last phase has an end condition, the <c>Raw.Update</c> or
/// <c>TransitionOn</c> 269 ports carry -- runs until that condition holds, as BossmodReborn runs it, not until its
/// first actor dies. Hope on the Waves, 2026-09-28: the module is keyed on the Imperial Centurion and is meant to last
/// the whole duty (its end is "left the duty"), so it holds the Magitek Hexadrone's mechanics too; it was dropped when
/// the Centurion died, and the Hexadrone was fought with nothing drawn. A trash-pack module ending on "all of these
/// dead" is the same shape.</para>
///
/// <para>Such a module can run past its boss, so it gives way when another module's boss turns up alive: BossmodReborn
/// loads several at once, Minerva runs one.</para>
/// </summary>
public static class ModuleLifetime
{
    /// <summary>
    /// The module is over: its own end has come, the duty was left, or -- for a module that sets no end of its own --
    /// its boss despawned, or died where that death ends the encounter.
    /// </summary>
    public static bool Ended(bool finished, bool leftDuty, bool hasOwnEnd, bool primaryDestroyed, bool primaryDeathEndsIt)
        => finished || leftDuty || (!hasOwnEnd && (primaryDestroyed || primaryDeathEndsIt));

    /// <summary>A module still running past its boss may give way to another module whose boss turns up.</summary>
    public static bool MayGiveWay(bool hasOwnEnd, bool primaryDead, bool primaryDestroyed)
        => hasOwnEnd && (primaryDead || primaryDestroyed);

    /// <summary>
    /// Has the player left where this module was loaded? A duty's module, when the duty is left. One loaded out in the
    /// world (a hunt mark, a world FATE: no duty at all) cannot end on "no duty", which is where it began: it ends on
    /// entering one, or on changing zone.
    /// </summary>
    public static bool LeftDuty(uint loadedCFC, uint loadedZone, uint cfc, uint zone)
        => loadedCFC != 0 ? cfc == 0 : cfc != 0 || zone != loadedZone;

    /// <summary>How near a boss the whole zone can see has to be before its module loads.</summary>
    public const float ReachYalms = 100f;

    /// <summary>How far from such a boss before its loaded module is dropped. Past <see cref="ReachYalms"/>, so a
    /// character at the edge does not load and drop it by turns.</summary>
    public const float LetGoYalms = 120f;

    /// <summary>
    /// Is this boss near enough for its module to be the player's business?
    /// <para>A module loads as soon as its boss exists, which everywhere else means the boss is within a hundred yalms
    /// or so: the game does not tell a client about anything farther. Eureka tells the whole zone about a notorious
    /// monster the moment it spawns. Lesath, 2026-12-08: its module loaded on four toons at once, the nearest more
    /// than a thousand yalms away. Minerva runs one module, so that one would have kept any other boss's from loading,
    /// and once anybody pulled Lesath it would have taken over every toon in the zone (an open-world fight is every
    /// player's once it is pulled): no cast-bar guesses for the trash they were on, and no walking to it.</para>
    /// <para>With no player to measure from it is not in reach; the next frame has one.</para>
    /// </summary>
    public static bool InReach(ModuleGroup group, WPos boss, WPos? player, float reach)
        => group != ModuleGroup.EurekaNM || player is { } p && (boss - p).LengthSq() <= reach * reach;
}
