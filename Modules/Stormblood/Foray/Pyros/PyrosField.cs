// Eureka Pyros: what the cast-bar guess (AutoHints) gets wrong. Everything else in the zone is still the guess, which
// reads shapes off the game's sheet. BossmodReborn has no Pyros fights (its Pyros.cs is the NM farm list only).
// Corrections rather than a boss module, as in Pagos: a Pyros NM is fought in open field among trash.
//  - Skoll (NM, R6.75). Three pulls of 2026-12-06 20:01-20:03, eight toons, recorded from four of them; shapes held
//    against every recorded player's spot when each hit landed:
//    - The Storm Within / Without: Skoll's own cast (2.7s) names no ground, and the hit comes from a helper with no
//      cast bar as the cast ends, so the guess drew nothing. Within (14044 -> 14053) is a circle on Skoll: 150k on
//      34k toons, three dead at 7.4-8.8y, missed at 18.5y. The sheet says 10; drawn from Skoll's edge until a miss
//      nearer than 18.5y says it is the plain 10. Without (14045 -> 14054) is the ring: five dead at 14.5-20.4y,
//      missed at 7.8-8.6y. Its hole is at the sheet's guessed 8, inside the nearest miss.
//    - Heavensward Howl: no omen, so the guess drew 90 degrees. It hit Saar (212k) 55 degrees off its facing at 8.1y
//      and missed at 63 and 81 degrees at 7-8y: 120 degrees. Range 8 + R: missed at 16y, 23 degrees off.
//    - Hoarhound Halo stays the guess (20 + R, 90 degrees): missed at 54 degrees and over, no recorded hit to size it.
//    - Endless Frost (14047, 3.7s) is a 50y circle with nowhere to go: 45-58k on toons of 31k. Not drawn. At the
//      elemental level of that night it kills every toon it reaches, whatever the dodge does.
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Pyros;

public enum AID : uint
{
    HeavenswardHowl = 14043, // Skoll->self, 3.7s cast, range 8+R 120-degree cone
    TheStormWithin = 14044, // Skoll->self, 2.7s cast, single-target; the hit is 14053, helper->self, no cast, circle
    TheStormWithout = 14045, // Skoll->self, 2.7s cast, single-target; the hit is 14054, helper->self, no cast, ring
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 598)]
public sealed class PyrosField : ZoneModule
{
    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.HeavenswardHowl] = new(a => new AOEShapeCone(8f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.TheStormWithin] = new(a => new AOEShapeCircle(10f + a.HitboxRadius)),
        [(uint)AID.TheStormWithout] = new(_ => new AOEShapeDonut(8f, 40f)),
    };

    private readonly CastCorrections casts;

    public PyrosField(WorldState ws) : base(ws)
    {
        this.casts = new CastCorrections(ws, Table);
    }

    protected override void Dispose(bool disposing)
    {
        this.casts.Dispose();
        base.Dispose(disposing);
    }

    public override bool ReplacesGuess(uint action) => this.casts.Replaces(action);

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints) => this.casts.AddForbiddenZones(hints);
}
