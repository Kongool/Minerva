// Eureka Anemos, The White Rider (NM, R3.92). Written from one pull of 26s, 2026-11-17 19:40; BossmodReborn has no Anemos fights.
//  - Geirrothr: a cone in front with no cast bar, 8s into the pull: eight strangers hit, 42,546 on one. So in front of
//    it is never a place for anyone but the toon it is on. One cleave seen, so no rhythm to rest it by; the sheet has no
//    angle either, and it is drawn at 120 degrees.
//  - Valfodr (a charge to a spot, the sheet's width of 6) and the three Death Sprites' Dark II (the sheet's cone)
//    were being cast when it died: shapes are the sheet's and nothing was seen to land.
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.TheWhiteRider;

public enum OID : uint
{
    Boss = 0x2195, // R3.92
    DeathSprite = 0x219C // R1.6
}

public enum AID : uint
{
    AutoAttack = 10766, // Boss->player, no cast, single-target
    Valfodr = 10762, // Boss->location, 4.7s cast, width 6 charge
    VoidCall = 10765, // Boss->self, 2.7s cast; calls the Death Sprites
    DarkII = 10767, // DeathSprite->self, 4.7s cast, range 50+R 60-degree cone
    Geirrothr = 10775 // Boss->self, no cast, range 6+R cone
}

sealed class Geirrothr(ModuleBase module) : UncastCleave(module, (uint)AID.Geirrothr, new AOEShapeCone(10.5f, 60f.Degrees()), 0d);
sealed class Valfodr(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.Valfodr, 3f);
sealed class DarkII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DarkII, new AOEShapeCone(51.6f, 30f.Degrees()));

sealed class TheWhiteRiderStates : StateMachineBuilder
{
    public TheWhiteRiderStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Geirrothr>()
            .ActivateOnEnter<Valfodr>()
            .ActivateOnEnter<DarkII>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7173u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class TheWhiteRider(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.DeathSprite));
    }
}
