// Eureka Hydatos: the casts the cast-bar guess gets wrong.
// Fire Toss and Water III land on their target wherever it has gone, not on the spot the cast carries.
// Nothing is drawn for the target; everyone else keeps clear of where the target is now.
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Hydatos;

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 639)]
public sealed class HydatosField : ZoneModule
{
    public const uint FireToss = 15449; // Hydatos Delphyne->player, 3.0s cast, range 5 circle on the target
    public const uint WaterIII = 14742; // Haokah Followed->player, 2.7s cast, range 8 circle on the target

    private static readonly AOEShapeCircle TossShape = new(6f);
    private static readonly AOEShapeCircle WaterShape = new(9f);

    private readonly record struct Toss(ulong Caster, ulong Target, DateTime Activation, AOEShapeCircle Shape);

    private readonly List<Toss> tosses = [];
    private readonly EventSubscriptions subscriptions;

    public HydatosField(WorldState ws) : base(ws)
    {
        this.subscriptions = new(
            ws.Actors.CastStarted.Subscribe(this.OnCastStarted),
            ws.Actors.CastFinished.Subscribe((caster, _) => this.tosses.RemoveAll(t => t.Caster == caster.InstanceID)),
            ws.Actors.Removed.Subscribe(a => this.tosses.RemoveAll(t => t.Caster == a.InstanceID)));
    }

    protected override void Dispose(bool disposing)
    {
        this.subscriptions.Dispose();
        base.Dispose(disposing);
    }

    private void OnCastStarted(Actor caster)
    {
        if (caster.CastInfo is { } cast && ShapeOf(cast.Action.ID) is { } shape && cast.TargetID != caster.InstanceID)
            this.tosses.Add(new(caster.InstanceID, cast.TargetID, this.World.FutureTime(cast.NPCRemainingTime), shape));
    }

    private static AOEShapeCircle? ShapeOf(uint action) => action switch
    {
        FireToss => TossShape,
        WaterIII => WaterShape,
        _ => null,
    };

    public override bool ReplacesGuess(uint action) => ShapeOf(action) != null;

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        foreach (var t in this.tosses)
            if (t.Target != player.InstanceID && this.World.Actors.Find(t.Target) is { IsDead: false } target)
                hints.AddForbiddenZone(t.Shape, target.Position, default, t.Activation);
    }
}
