// Eureka Pyros: what the cast-bar guess (AutoHints) gets wrong. Everything else in the zone is still the guess, which
// reads shapes off the game's sheet. BossmodReborn has no Pyros fights (its Pyros.cs is the NM farm list only).
// Corrections rather than a boss module, as in Pagos: a Pyros NM is fought in open field among trash.
//  - Skoll (NM, R6.75). One pull of 2026-12-06 20:01-20:03, eight toons, recorded from four of them; shapes held
//    against every recorded player's spot when each hit landed:
//    - The Storm Within / Without: Skoll's own cast (2.7s) names no ground, and the hit comes from a helper with no
//      cast bar as the cast ends, so the guess drew nothing. Within (14044 -> 14053) is a circle on Skoll: 150k on
//      34k toons, three dead at 7.4-8.8y, missed at 18.5y. The sheet says 10; drawn from Skoll's edge until a miss
//      nearer than 18.5y says it is the plain 10. Without (14045 -> 14054) is the ring: five dead at 14.5-20.4y,
//      missed at 7.8-8.6y. Its hole is at the sheet's guessed 8, inside the nearest miss.
//    - Heavensward Howl: no omen, so the guess drew 90 degrees. It hit Saar (212k) 55 degrees off its facing at 8.1y
//      and missed at 63 and 81 degrees at 7-8y: 120 degrees. Range 8 + R: missed at 16y, 23 degrees off.
//    - Hoarhound Halo: missed at 54 degrees and over, no recorded hit to size it; Skoll ends it facing the opposite way,
//      so the Skoll module (Skoll.cs) draws it both ways. Not here.
//    - Endless Frost (14047, 3.7s) is a 50y circle with nowhere to go: 45-58k on toons of 31k. Not drawn. At the
//      elemental level of that night it kills every toon it reaches, whatever the dodge does.
//  - Recordings of 2026-12-10, eight toons, four recorded; shapes held against where each recorded player stood:
//    - Matanga Castaway's Spin (13984) and Val Gigantopithecus's Butcher (14022) have no cast bar: a cone in front of
//      the mob, on whoever it is fighting and anyone beside them. Spin, 19 times in 63s on Dux's field: 9,434 and
//      9,627 on Miso'rry (30,922), standing in front with the toon it was on, 2.6s and 1.5s before Plasma Drop's
//      12,759 killed him.
//      It reached 7.8y from a mob standing still (the sheet's 5 + R 2.47, and the toon's own half yalm) and missed
//      at 8.2y. It goes where the mob faces when it fires: off the hit's own rotation every hit but four was within
//      33 degrees and every miss past 44, the four being mid-turn. Neither thing known beforehand says where that
//      will be: off the facing a moment earlier hits ran to 62 degrees, and one mob spun at two toons 99 and 132
//      degrees off the line to its target, which stood behind it untouched. So the sheet's 120 degrees is drawn both
//      ways, round its facing and round the line to its target. Butcher (sheet 6 + R 3, no angle): hit 24 degrees
//      off at 8.1y, missed at 94; drawn at 120 too until a miss says less. The toon the mob is on is left be.
//      Drawn all the time, recorded toons stood on that ground a quarter to over half of the fight, so it follows
//      the mob's own rhythm: one Spin as it engages, then never another inside 12.1s (28 gaps across two fields,
//      12.1s to 27.6s, most 13s to 17s). The cone is down for 11s after each one. Butcher has one gap, 13.1s, and is
//      given the same rest on the strength of it and of sharing Spin's order of attacks.
//    - Lamebrix Strikebocks: Plannyplot (13541, 3.7s) names no ground; Gobspin Whooshdrops (13535, no cast) lands
//      1.2s after it on everyone near him: all eight toons, 2.7y to 7.4y, 7,289 at most. One pull, so whether
//      Plannyplot can end otherwise is not known. Sheet circle 8, drawn from his edge.
//    - Penthesilea: Center of Convection (13278) is a ring whose hole the sheet does not carry: the guess's 8 was
//      too big. Missed at 4.6y to 6.0y, hit at 6.4y to 7.2y (46,130 at most): 6.
//    - Penthesilea: Dramatic Flare (13277, 4.7s) is cast on a player and lands on that player, 8y round them, wherever
//      they have walked: the guess leaves its circle where they stood when the cast began. The one cast on a toon
//      of ours (Think Twice, who walked 9.6y during it) hit him and Soaking Wet 0.5y from him and missed from 10.5y;
//      the other two were on strangers, whose positions recordings do not keep. Drawn round the player as well.
//    - Ying-Yang: Sadistic Attack (13322, sheet cone 30, no angle; the guess drew 90 degrees). Three casts: hit from
//      51 degrees one side to 104 the other, missed at 107 and 108 and behind. 210 degrees.
//    - Not drawn: Dux's Spark (13431, 2.2s) reaches 30y from his middle (hit at 27.1y, missed at 29.9y) and nobody
//      was nearer than 22.9y, so whether it has a hole is not known; the Embers' Ungentle Breeze and Moth to the Flame
//      after Mutation hit for 583 and 3,287 at most.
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

            // Cleaves with no cast bar: in front of one of these that is fighting somebody else is never a place to
            // stand. It fires where it faces, and it is turning to whoever it is on: both are drawn. Not for the
            // rest it takes after one.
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
