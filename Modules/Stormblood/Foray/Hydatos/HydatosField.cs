// Eureka Hydatos: what the cast-bar guess (AutoHints) gets wrong. Everything else in the zone is still the guess.
//  - The Hydatos Delphyne's Fire Toss (3.0s) is cast ON a player and lands on that player wherever it has gone: 5y
//    round it. The cast carries the spot the player stood on when it began, and the guess (and BossmodReborn's Ceto,
//    which draws it as a plain circle) drew 5y round that spot. 2026-12-12, eleven casts on tracked toons: every
//    target walked 5.5y to 6.6y out of the drawn circle and was hit anyway, and three times it walked into friends
//    or they dodged the same phantom the same way -- Saar, Grakur and Rosa died 2.3y to 3.1y from Korha, Miso'rry
//    3.4y. Nearest miss 7.0y from the target. It took 33,000 to 45,000 off toons with 31,000 to 34,000 HP (strangers
//    2,000 to 9,000 mostly; Korha 16,000 to 22,000).
//    So: nothing for the target, who cannot get away from it and should not drag it about; for everyone else 6y
//    round the target, where it is now.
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
