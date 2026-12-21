namespace Minerva.Components;

/// <summary>
/// "Stand in front of the orb": a moving orb has to be body-blocked before it reaches its target. BossmodReborn's
/// one-yalm box activating at <see cref="DateTime.MaxValue"/> does not work here: the solver never looks at a zone
/// that late, and the box is thinner than the safety margin (the Porta Decumana's Aetheroplasm orbs).
/// </summary>
public static class OrbIntercept
{
    /// <summary>Half-width of the path, in yalms: a yalm of it is usable at the default margin, all within an orb's reach.</summary>
    public const float PathRadius = 2f;

    /// <summary>How far ahead of an orb its path counts, in yalms, when nothing nearer stops it.</summary>
    public const float MaxLead = 8f;

    /// <summary>
    /// One zone forbidding everything except the path just ahead of each orb, or null with no orbs.
    /// Paths stop short of <paramref name="destination"/>'s hitbox when given.
    /// </summary>
    public static ShapeDistance? Zone(IReadOnlyList<Actor> orbs, Actor? destination = null)
    {
        var count = orbs.Count;
        if (count == 0)
            return null;

        var paths = new ShapeDistance[count];
        for (var i = 0; i < count; ++i)
        {
            var orb = orbs[i];
            var lead = MaxLead;
            if (destination != null)
            {
                var room = (destination.Position - orb.Position).Length() - destination.HitboxRadius - PathRadius;
                lead = Math.Clamp(room, 0.5f, MaxLead);
            }

            paths[i] = new SDInvertedCapsule(orb.Position, orb.Rotation.ToDirection(), lead, PathRadius);
        }

        return new SDIntersection(paths);
    }

    /// <summary>Contact reach of a player's hitbox, in yalms, added to an orb's own radius.</summary>
    public const float PlayerHitbox = 0.5f;

    /// <summary>The smallest radius the solver can always stand inside: no point is further than 0.71 yalms from a cell centre.</summary>
    public const float StandableRadius = 0.75f;

    /// <summary>
    /// Ground from which a player touches this orb, moving or not: a circle of the orb's own radius centred half
    /// a yalm ahead of it. It stands in for BossmodReborn's one-yalm box, which is too thin for the grid.
    /// </summary>
    public static ShapeDistance Touch(Actor orb)
        => new SDInvertedCircle(orb.Position + (PlayerHitbox * orb.Rotation.ToDirection()), MathF.Max(orb.HitboxRadius, StandableRadius));
}
