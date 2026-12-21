// Eureka Hydatos: the casts the cast-bar guess gets wrong.
// The Hydatos Delphyne's Fire Toss lands on its target wherever the target has gone, not on the spot the cast carries.
// Nothing is drawn for the target; everyone else keeps 6y from where the target is now.
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Hydatos;

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 639)]
public sealed class HydatosField : ZoneModule
{
    public const uint FireToss = 15449; // Hydatos Delphyne->player, 3.0s cast, range 5 circle on the target

    private static readonly AOEShapeCircle TossShape = new(6f);

    private readonly record struct Toss(ulong Caster, ulong Target, DateTime Activation);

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
        if (caster.CastInfo is { } cast && cast.Action.ID == FireToss && cast.TargetID != caster.InstanceID)
            this.tosses.Add(new(caster.InstanceID, cast.TargetID, this.World.FutureTime(cast.NPCRemainingTime)));
    }

    public override bool ReplacesGuess(uint action) => action == FireToss;

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        foreach (var t in this.tosses)
            if (t.Target != player.InstanceID && this.World.Actors.Find(t.Target) is { IsDead: false } target)
                hints.AddForbiddenZone(TossShape, target.Position, default, t.Activation);
    }
}
