namespace Minerva;

/// <summary>
/// A boss in the open world with no arena: an Occult Crescent FATE, a hunt. As in BossmodReborn, a 30 yalm circle
/// that follows the boss.
/// </summary>
public abstract class OpenWorldFate(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, primary.Position, new ArenaBoundsCircle(DefaultRadius))
{
    /// <summary>BossmodReborn's own figure for an open-world fight.</summary>
    public const float DefaultRadius = 30f;

    /// <summary>The last FATE the game reported with this boss inside it.</summary>
    private FateState fought;

    protected override void OnUpdate()
    {
        // Prefer the FATE's own boundary: walking out of it drops participation.
        var fate = this.World.ActiveFate;

        // The game reports only the FATE the player stands in, so keep the last one the boss was inside: the way
        // back in is measured against it (Iambe's forced march).
        if (fate.Active && fate.Contains(this.PrimaryActor.Position))
            this.fought = fate;
        else if (!fate.Active)
            fate = this.fought;

        if (fate.Active)
        {
            this.Center = fate.Center;
            if (this.Bounds is not ArenaBoundsCircle c || MathF.Abs(c.Radius - fate.Radius) > 0.5f)
                this.Bounds = new ArenaBoundsCircle(fate.Radius);
            return;
        }

        // No FATE reported (a hunt, a lone NM): follow the boss, which walks.
        if (!this.PrimaryActor.IsDeadOrDestroyed)
            this.Center = this.PrimaryActor.Position;
    }
}

/// <summary>BossmodReborn's name for a boss with no arena; the same as <see cref="OpenWorldFate"/>.</summary>
public abstract class SimpleBossModule(WorldState ws, Actor primary) : OpenWorldFate(ws, primary);
