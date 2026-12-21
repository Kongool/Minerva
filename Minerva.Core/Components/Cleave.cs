namespace Minerva.Components;

/// <summary>
/// Cleaving auto-attacks: an enemy's swing covers a shape aimed at its current target, so everyone else must
/// stay out of it. An empty <paramref name="enemyOID"/> means the module's primary actor. Ported from
/// BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class Cleave(ModuleBase module, uint aid, AOEShape shape, uint[]? enemyOID = null, bool activeForUntargetable = false, bool originAtTarget = false, bool activeWhileCasting = true) : CastCounter(module, aid)
{
    public readonly AOEShape Shape = shape;
    public readonly bool ActiveForUntargetable = activeForUntargetable;
    public readonly bool ActiveWhileCasting = activeWhileCasting;
    public readonly bool OriginAtTarget = originAtTarget;
    public DateTime NextExpected;
    public readonly uint[] EnemyOID = enemyOID ?? [module.PrimaryActor.OID];

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        foreach (var e in this.OriginsAndTargets())
        {
            if (actor != e.target && this.Shape.Check(actor.Position, e.origin.Position, e.angle))
            {
                hints.Add("GTFO from cleave!");
                return;
            }
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var e in this.OriginsAndTargets())
        {
            if (actor != e.target)
                hints.AddForbiddenZone(this.Shape, e.origin.Position, e.angle, this.NextExpected);
            else
                this.AddTargetSpecificHints(actor, e.origin, hints);
        }
    }

    /// <summary>
    /// For the cleave's own target: each other party member becomes a forbidden direction (for a circle, a
    /// forbidden spot), so the cleave stays pointed at empty ground.
    /// </summary>
    protected void AddTargetSpecificHints(Actor actor, Actor source, AIHints hints, DateTime activation = default)
    {
        foreach (var a in this.World.Party.WithoutSlot())
        {
            if (a == actor)
                continue;
            this.AvoidAiming(a, source, hints, activation);
        }
        if (this.AvoidOwnPet)
            foreach (var a in this.World.Actors)
            {
                // a pet standing over the enemy's centre is in every swing, and the direction to it is noise
                if (a.OwnerID != actor.InstanceID || a.Type is not (ActorType.Pet or ActorType.Chocobo) || a.IsDead)
                    continue;
                var dist = (a.Position - source.Position).Length();
                if (dist > a.HitboxRadius)
                    this.AvoidAiming(a, source, hints, activation, a.HitboxRadius);
            }
    }

    // `reach` widens the shape by the actor's hitbox: a familiar is 1 to 2 yalms across.
    private void AvoidAiming(Actor a, Actor source, AIHints hints, DateTime activation, float reach = 0f)
    {
        var dist = (a.Position - source.Position).Length();
        switch (this.Shape)
        {
            case AOEShapeCircle circle:
                hints.AddForbiddenZone(new AOEShapeCircle(circle.Radius + reach), a.Position, default, activation);
                break;
            case AOEShapeCone cone:
                var pad = reach > 0f && dist > 0f ? Angle.Asin(Math.Min(1f, reach / dist)) : default;
                hints.AddForbiddenZone(new SDCone(source.Position, 100f, source.AngleTo(a), cone.HalfAngle + pad), activation);
                break;
            case AOEShapeRect rect:
                if (dist > 0f)
                    hints.AddForbiddenZone(new SDCone(source.Position, 100f, source.AngleTo(a), Angle.Asin(Math.Min(1f, (rect.HalfWidth + reach) / dist))), activation);
                break;
        }
    }

    /// <summary>
    /// Whether a zone added earlier this frame is timed to land, or is one the character stands in: stepping round
    /// a cleave must never cost the walk to a safe spot (Ymir's Head Snatch). The cleave must be activated after the
    /// fight's other components.
    /// </summary>
    protected bool TimedMechanicPending(AIHints hints)
    {
        foreach (var z in hints.ForbiddenZones)
        {
            if (z.Activation == DateTime.MaxValue)
                continue;
            if (z.Activation != default || z.ShapeDistance.Distance(hints.PlayerPosition) <= 0f)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Also keep the cleave off the viewer's own pet when the viewer holds the enemy: a Crucible of the Unbroken
    /// familiar stands in melee beside the beastmaster (Guttler).
    /// </summary>
    protected virtual bool AvoidOwnPet => false;

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var e in this.OriginsAndTargets())
            this.Arena.OutlineShape(this.Shape, e.origin.Position, e.angle, Colors.Danger);
    }

    /// <summary>Each live cleaving enemy paired with its current target and the angle between them.</summary>
    public virtual List<(Actor origin, Actor target, Angle angle)> OriginsAndTargets()
    {
        var origins = new List<(Actor, Actor, Angle)>();
        foreach (var enemy in this.Module.Enemies(this.EnemyOID))
        {
            if (enemy.IsDead)
                continue;
            if (!this.ActiveForUntargetable && !enemy.IsTargetable)
                continue;
            if (!this.ActiveWhileCasting && enemy.CastInfo != null)
                continue;
            if (this.World.Actors.Find(enemy.TargetID) is { } target)
                origins.Add((this.OriginAtTarget ? target : enemy, target, Angle.FromDirection(target.Position - enemy.Position)));
        }
        return origins;
    }
}
