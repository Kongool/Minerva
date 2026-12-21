namespace Minerva.Components;

/// <summary>
/// A status makes the player slide <paramref name="distance"/> forward on every move: a forward knockback.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). The slide always follows the player's facing
/// (BMR uses the camera in legacy movement), and <paramref name="stopAfterWall"/> stops at the wall, not past it.
/// </summary>
public abstract class ThinIce(ModuleBase module, float distance, bool createForbiddenZones = false, uint statusID = 911u, bool stopAtWall = false, bool stopAfterWall = false)
    : GenericKnockback(module, stopAtWall: stopAtWall || stopAfterWall)
{
    public readonly uint StatusID = statusID;
    public readonly float Distance = distance;
    public BitMask Mask;

    private static readonly WDir offset = new(default, 1f);

    public override ReadOnlySpan<Knockback> ActiveKnockbacks(int slot, Actor actor)
        => this.Mask[slot] ? new Knockback[1] { new(actor.Position, this.Distance, default, default, actor.Rotation, Kind.DirForward) } : [];

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == this.StatusID)
            this.Mask.Set(this.World.Party.FindSlot(actor.InstanceID));
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == this.StatusID)
            this.Mask.Clear(this.World.Party.FindSlot(actor.InstanceID));
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        var movements = this.CalculateMovements(slot, actor);
        if (movements.Count != 0 && this.DestinationUnsafe(slot, actor, movements[0].to))
            hints.Add("You are risking to slide into danger!");
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        base.DrawArenaForeground(pcSlot, pc);
        if (this.Mask[pcSlot])
            this.Arena.ZoneCircleOutline(pc.Position, this.Distance, Colors.Vulnerable);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (!createForbiddenZones || !this.Mask[slot])
            return;
        // only the landing rings are safe: one slide, two slides, or not moving at all
        var pos = actor.Position;
        var ddistance = 2f * this.Distance;
        hints.AddForbiddenZone(new SDIntersection(
        [
            new SDInvertedDonut(pos, this.Distance, this.Distance + 1.2f),
            new SDInvertedDonut(pos, ddistance, ddistance + 1.2f),
            new SDInvertedRect(pos, offset, 0.5f, 0.5f, 0.5f),
        ]), DateTime.MaxValue);
    }
}
