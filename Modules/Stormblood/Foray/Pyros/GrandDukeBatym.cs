// Eureka Pyros, Grand Duke Batym (NM, R2.5). Written from one pull of 37s, 2026-12-10 20:58; BossmodReborn has no Pyros fights.
//  - Shapes are the sheet's; no toon of ours was hit by a cone or a Dome.
//  - Demonic Flame hit 32 at once (3,885 at most), seven of ours at 1.5y to 9.9y, and missed the eighth at 19.5y. One
//    cast: whether that is range or cover is not known, so it is announced and not dodged.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.GrandDukeBatym;

public enum OID : uint
{
    Boss = 0x248B, // R2.5
    DemonsElemental = 0x2564 // R1.6
}

public enum AID : uint
{
    AutoAttack = 13358, // Boss->player, no cast, single-target
    VoidCall = 13317, // Boss->self, 2.2s cast; calls the Demon's Elementals
    DemonicFlame = 13352, // Boss->self, 3.7s cast, range 50 circle on the sheet
    DarkDome = 13355, // Boss->location, 2.7s cast, range 6 circle
    Condemnation = 13356, // Boss->self, 2.2s cast, range 6+R 90-degree cone
    DarkII = 13357 // DemonsElemental->self, 4.7s cast, range 50+R 60-degree cone
}

sealed class DemonicFlame(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.DemonicFlame);
sealed class DarkDome(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DarkDome, 6f);
sealed class Condemnation(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Condemnation, new AOEShapeCone(8.5f, 45f.Degrees()));
sealed class DarkII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DarkII, new AOEShapeCone(51.6f, 30f.Degrees()));

sealed class GrandDukeBatymStates : StateMachineBuilder
{
    public GrandDukeBatymStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<DemonicFlame>()
            .ActivateOnEnter<DarkDome>()
            .ActivateOnEnter<Condemnation>()
            .ActivateOnEnter<DarkII>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7746u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class GrandDukeBatym(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.DemonsElemental));
    }
}
