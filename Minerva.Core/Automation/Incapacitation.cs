namespace Minerva;

/// <summary>
/// Statuses that take the character's legs away: the game ignores input while one is on, though the mover still
/// reports driving, so a hit taken during it is not a late dodge. Add ids as they are met.
/// </summary>
public static class Incapacitation
{
    /// <summary>Status ids that stop movement, each with the word a report uses for the state.</summary>
    private static readonly (uint ID, string State)[] Blockers =
    [
        (149u, "stunned"),       // seen: Orthos Mirrorknight, Double Hex Eye
        (3u, "asleep"),
        (13u, "bound"),
        (2518u, "bound"),        // named Bind by three ported status enums
        (610u, "petrified"),     // named Petrification by several ported enums (Echidna, Ferdiad)
        (3007u, "petrified"),    // seen: Eye to Eye
        (1958u, "terrified"),
        (4235u, "rooted by your own Rage"),   // seen: Phantom Berserker's Rage, ten seconds, Forbidden Folios
        // seen: Lauda's Unseen Force: bound 7.0s, then petrified 1-2s
        (5555u, "bound"),
        (4891u, "petrified"),
        (3519u, "frozen"),       // seen: Chimera's Ram's Keeper ice, Deep Freeze, 10s
    ];

    /// <summary>The state this actor is stuck in ("stunned", "bound", ...), or null when it can move.</summary>
    public static string? Blocking(Actor? actor)
    {
        if (actor == null)
            return null;
        for (var i = 0; i < Blockers.Length; ++i)
            if (actor.FindStatus(Blockers[i].ID) != null)
                return Blockers[i].State;
        return null;
    }
}
