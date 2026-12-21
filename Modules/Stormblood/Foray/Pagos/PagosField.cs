// Eureka Pagos: the casts the cast-bar guess gets wrong. Corrections, not a boss module, which would turn the guess
// off for the trash a Pagos NM is fought among. BossmodReborn has no Pagos fights.
// Voretooth's cones have no omen: Buffet and Heavy Toss measured 120 degrees, Frozen Mist at most 90.
// Heavy Scrapline has no cast bar but comes every 32.5s to 33.6s, so its 11y circle is drawn from that clock; the
// first of a pull cannot be known.
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Pagos;

public enum AID : uint
{
    FrozenMist = 11883, // Voretooth->self, 3.7s cast, range 40+R cone, Deep Freeze
    Buffet = 11884, // Voretooth->self, 3.7s cast, range 8+R 120-degree cone
    HeavyToss = 11885, // Voretooth->self, 3.7s cast, range 15 120-degree cone
    HeavyScrapline = 11886, // Voretooth->self, no cast, range 11 circle
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 581)]
public sealed class PagosField : ZoneModule
{
    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.FrozenMist] = new(a => new AOEShapeCone(40f + a.HitboxRadius, 45f.Degrees())),
        [(uint)AID.Buffet] = new(a => new AOEShapeCone(8f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.HeavyToss] = new(_ => new AOEShapeCone(15f, 60f.Degrees())),
    };

    private const float ScraplineRadius = 11f;
    private const double ScraplineEvery = 32.5d; // the shortest gap seen
    private const double ScraplineAhead = 2.5d; // 7y from Voretooth's edge to the rim is 1.2s on foot
    private const double ScraplineLate = 3d; // the longest gap seen was 1.2s over the shortest; past this it is not coming

    private static readonly AOEShapeCircle ScraplineShape = new(ScraplineRadius);

    private readonly CastCorrections casts;
    private readonly EventSubscriptions subscriptions;
    private readonly Dictionary<ulong, DateTime> scraplineDue = []; // by caster: the earliest the next one can land

    public PagosField(WorldState ws) : base(ws)
    {
        this.casts = new CastCorrections(ws, Table);
        this.subscriptions = new(
            ws.Actors.CastEvent.Subscribe((actor, ev) =>
            {
                if (ev.Action.ID == (uint)AID.HeavyScrapline)
                    this.scraplineDue[actor.InstanceID] = ws.FutureTime(ScraplineEvery);
            }),
            ws.Actors.Removed.Subscribe(actor => this.scraplineDue.Remove(actor.InstanceID)));
    }

    protected override void Dispose(bool disposing)
    {
        this.subscriptions.Dispose();
        this.casts.Dispose();
        base.Dispose(disposing);
    }

    public override bool ReplacesGuess(uint action) => this.casts.Replaces(action);

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        this.casts.AddForbiddenZones(hints);
        var now = this.World.CurrentTime;
        foreach (var (id, due) in this.scraplineDue)
        {
            if (now < due.AddSeconds(-ScraplineAhead) || now > due.AddSeconds(ScraplineLate))
                continue;
            // Not for whoever Voretooth is on: it follows them, and the circle with it, onto the toons that did step out.
            if (this.World.Actors.Find(id) is { IsDead: false } caster && caster.TargetID != player.InstanceID)
                hints.AddForbiddenZone(ScraplineShape, caster.Position, default, due);
        }
    }
}
