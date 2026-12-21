// Eureka Pyros: corrections to the cast-bar guess. BossmodReborn has no Pyros fights.
// The Storms hit from a helper with no cast bar. Within is drawn from Skoll's edge; the sheet's 10 may be from its middle.
// Spin and Butcher have no cast bar and fire where the mob faces, not always at its target: drawn both ways.
// Butcher's angle is unknown, drawn as Spin's 120 degrees. Dramatic Flare follows the player it was cast on.
// Measured, not on the sheet: Heavensward Howl 120 degrees, Sadistic Attack 210, Center of Convection's hole 6y.
// Not drawn: Endless Frost (50y circle, nowhere to go), Dux's Spark (hole unknown), Hoarhound Halo (in Skoll.cs).
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Pyros;

public enum AID : uint
{
    HeavenswardHowl = 14043, // Skoll->self, 3.7s cast, range 8+R 120-degree cone
    TheStormWithin = 14044, // Skoll->self, 2.7s cast, single-target; the hit is 14053, helper->self, no cast, circle
    TheStormWithout = 14045, // Skoll->self, 2.7s cast, single-target; the hit is 14054, helper->self, no cast, ring
    Plannyplot = 13541, // Lamebrix Strikebocks->self, 3.7s cast, single-target; Gobspin Whooshdrops follows
    GobspinWhooshdrops = 13535, // Lamebrix Strikebocks->self, no cast, 1.2s after Plannyplot, circle 8+R
    DramaticFlare = 13277, // Penthesilea->player, 4.7s cast, circle 8 on that player
    CenterOfConvection = 13278, // Penthesilea->self, 2.7s cast, ring with a 6y hole
    SadisticAttack = 13322, // Ying-Yang->self, 3.7s cast, range 30+R 210-degree cone
    Spin = 13984, // Matanga Castaway->self, no cast, range 5+R 120-degree cone
    Butcher = 14022, // Val Gigantopithecus->self, no cast, range 6+R cone
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 598)]
public sealed class PyrosField : ZoneModule
{
    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.HeavenswardHowl] = new(a => new AOEShapeCone(8f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.TheStormWithin] = new(a => new AOEShapeCircle(10f + a.HitboxRadius)),
        [(uint)AID.TheStormWithout] = new(_ => new AOEShapeDonut(8f, 40f)),
        [(uint)AID.Plannyplot] = new(a => new AOEShapeCircle(8f + a.HitboxRadius),
            new CastCorrections.FollowUp(a => new AOEShapeCircle(8f + a.HitboxRadius), 2.5d, (uint)AID.GobspinWhooshdrops)),
        [(uint)AID.CenterOfConvection] = new(_ => new AOEShapeDonut(6f, 60f)),
        [(uint)AID.SadisticAttack] = new(a => new AOEShapeCone(30f + a.HitboxRadius, 105f.Degrees())),
    };

    private const uint MatangaCastaway = 0x2500;
    private const uint ValGigantopithecus = 0x250B;
    private const uint Penthesilea = 0x2486;

    // reach from the mob's middle: the sheet's range, its radius, and the half yalm of the toon it touches
    private static readonly AOEShapeCone Spin = new(8f, 60f.Degrees());
    private static readonly AOEShapeCone Butcher = new(9.5f, 60f.Degrees());
    private static readonly AOEShapeCircle DramaticFlare = new(8.5f);

    /// <summary>How long a mob that has just cleaved is safe to stand in front of: its shortest gap was 12.1s.</summary>
    private const double CleaveRest = 11d;

    private readonly CastCorrections casts;
    private readonly Dictionary<ulong, DateTime> cleaved = [];
    private readonly EventSubscriptions subscriptions;

    public PyrosField(WorldState ws) : base(ws)
    {
        this.casts = new CastCorrections(ws, Table);
        this.subscriptions = new(
            ws.Actors.CastEvent.Subscribe((caster, ev) =>
            {
                if (ev.Action.ID is (uint)AID.Spin or (uint)AID.Butcher)
                    this.cleaved[caster.InstanceID] = ws.CurrentTime;
            }),
            ws.Actors.Removed.Subscribe(a => this.cleaved.Remove(a.InstanceID)));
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

        foreach (var a in World.Actors)
        {
            if (a.IsDeadOrDestroyed)
                continue;

            // No cast bar: drawn along its facing and towards its target, except in the rest after a cleave.
            if (a.OID is MatangaCastaway or ValGigantopithecus)
            {
                if (!a.InCombat || a.TargetID == player.InstanceID)
                    continue;
                if (this.cleaved.TryGetValue(a.InstanceID, out var last) && (World.CurrentTime - last).TotalSeconds < CleaveRest)
                    continue;
                var cleave = a.OID == MatangaCastaway ? Spin : Butcher;
                hints.AddForbiddenZone(cleave, a.Position, a.Rotation);
                if (World.Actors.Find(a.TargetID) is { IsDeadOrDestroyed: false } target && (target.Position - a.Position).LengthSq() > 0.01f)
                    hints.AddForbiddenZone(cleave, a.Position, Angle.FromDirection(target.Position - a.Position));
            }
            else if (a.OID == Penthesilea && a.CastInfo is { } cast && cast.Action.ID == (uint)AID.DramaticFlare
                && cast.TargetID != player.InstanceID && World.Actors.Find(cast.TargetID) is { IsDeadOrDestroyed: false } marked)
            {
                // lands on the player it was cast on, wherever they have walked to
                hints.AddForbiddenZone(DramaticFlare, marked.Position, default, World.FutureTime(cast.NPCRemainingTime));
            }
        }
    }
}
