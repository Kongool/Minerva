// Eureka Pyros, Skoll (NM, R6.75). Written from one pull of about 110s, 2026-12-06 20:01, cut into three recordings; BossmodReborn has no Pyros fights.
//  - Heavensward Howl and the two Storms are drawn by PyrosField, which runs beside this module and has the
//    measurements; they are named here so the cast-bar guess does not draw them a second time from the sheet.
//  - Hoarhound Halo: cast at -140 degrees, it landed with Skoll facing 40, the opposite way, on 17 strangers, and Skoll
//    then turned back to its target. Which way the cone went is not known: of ours only Korha and Grakur were alive,
//    and both were missed, Korha 54 degrees off the cast at 8.8y and Grakur 47 degrees off the other way at 7.6y. So
//    it is drawn both ways, 90 degrees each (the widest those misses allow; the sheet has no angle), and Skoll's flanks
//    are the place to be. One cast seen; a hit on a toon of ours will say which half to drop.
//  - Ancient Glacier: three circles of 6 dropped at spots by helpers; the sheet's, none seen to land.
//  - Endless Frost hit all 31 in reach, 58,169 at most.
//  - The Firestone Golem and the Carrion Griffin stand in its FATE; their casts are the cast-bar guess's.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Skoll;

public enum OID : uint
{
    Boss = 0x2488, // R6.75
    Helper = 0x25A5 // R0.5
}

public enum AID : uint
{
    AutoAttack = 14036, // Boss->player, no cast, single-target
    HeavenswardHowl = 14043, // Boss->self, 3.7s cast, range 8+R 120-degree cone
    TheStormWithin = 14044, // Boss->self, 2.7s cast, single-target; the hit is TheStormWithinHit
    TheStormWithout = 14045, // Boss->self, 2.7s cast, single-target; the hit is TheStormWithoutHit
    EclipticBite = 14046, // Boss->player, 2.7s cast, single-target
    EndlessFrost = 14047, // Boss->self, 3.7s cast, raidwide
    HoarhoundHalo = 14048, // Boss->self, 2.7s cast, range 20+R cone; Skoll turns right round as it lands
    AncientGlacierVisual = 14049, // Boss->self, 2.7s cast, single-target
    ArcaneHowl = 14051, // Boss->self, 2.7s cast, single-target
    TheStormWithinHit = 14053, // Helper->self, no cast, range 10+R circle
    TheStormWithoutHit = 14054, // Helper->self, no cast, ring
    AncientGlacier = 14055 // Helper->location, 2.5s cast, range 6 circle
}

sealed class EndlessFrost(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.EndlessFrost);
sealed class HoarhoundHalo(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HoarhoundHalo, new AOEShapeCone(26.75f, 45f.Degrees()));
sealed class HoarhoundHaloBehind(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HoarhoundHalo, new AOEShapeCone(26.75f, 45f.Degrees(), 180f.Degrees()));
sealed class AncientGlacier(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.AncientGlacier, 6f);

sealed class SkollStates : StateMachineBuilder
{
    public SkollStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<EndlessFrost>()
            .ActivateOnEnter<HoarhoundHalo>()
            .ActivateOnEnter<HoarhoundHaloBehind>()
            .ActivateOnEnter<AncientGlacier>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7739u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Skoll(WorldState ws, Actor primary) : EurekaNM(ws, primary);
