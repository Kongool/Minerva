namespace Minerva;

/// <summary>Decides whether the player is in a fight worth recording, when no module claims it.</summary>
public static class EncounterTrigger
{
    /// <summary>How many times the player's HP an enemy must have to count as a boss worth recording.</summary>
    public const float BossHPMultiple = 10f;

    /// <summary>How close that enemy must be: larger than any arena, far smaller than a zone.</summary>
    public const float MaxDistance = 50f;

    /// <summary>
    /// The enemy the player is fighting, or null: it must be big, near and in combat, as must the player. "Big" is ten
    /// times the player's HP, or the game's own boss flag (<paramref name="flaggedBoss"/>, by the enemy's id), because
    /// no HP multiple fits a synced low-level dungeon.
    /// </summary>
    public static Actor? NearbyEngagedBoss(Actor? player, IEnumerable<Actor> actors, Func<uint, bool>? flaggedBoss = null)
    {
        if (player == null || player.HPMP.MaxHP == 0 || !player.InCombat)
            return null;

        var floor = player.HPMP.MaxHP * BossHPMultiple;
        var reachSq = MaxDistance * MaxDistance;
        foreach (var a in actors)
        {
            if (a.IsAlly || !a.InCombat || !a.IsTargetable || a.IsDeadOrDestroyed)
                continue;
            if (a.HPMP.CurHP == 0 || a.HPMP.MaxHP < floor && flaggedBoss?.Invoke(a.OID) != true)
                continue;
            if ((a.Position - player.Position).LengthSq() > reachSq)
                continue;
            return a;
        }

        return null;
    }
}
