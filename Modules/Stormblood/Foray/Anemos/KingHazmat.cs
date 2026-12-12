// Eureka Anemos, King Hazmat (NM, R3.75). Written from two pulls of 98s and 12s, 2026-11-17 20:05 and 20:08; BossmodReborn has no Anemos fights.
//  - Scalding Scolding: a cone at its target, 48,473 on the one player it hit. The sheet has no angle for it and nobody
//    of ours stood near, so it is drawn at 120 degrees until a miss says less.
//  - Self-destruct: the Duds that Bombshell Drop leaves; the sheet's circle of 8, which hit nobody of ours.
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.KingHazmat;

public enum OID : uint
{
    Boss = 0x2177, // R3.75
    Hazmat = 0x2178, // R3.75
    Dud = 0x2179 // R0.6
}

public enum AID : uint
{
    AutoAttack = 10838, // Boss->player, no cast, single-target
    ScaldingScolding = 10742, // Boss->player, 3.7s cast, range 8+R cone
    BombshellDrop = 10745, // Boss->self, 2.7s cast, single-target; drops the Duds
    SelfDestruct = 10747 // Dud->self, 2.7s cast, range 8 circle
}

sealed class ScaldingScolding(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ScaldingScolding, new AOEShapeCone(11.75f, 60f.Degrees()));
sealed class SelfDestruct(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SelfDestruct, 8f);

sealed class KingHazmatStates : StateMachineBuilder
{
    public KingHazmatStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ScaldingScolding>()
            .ActivateOnEnter<SelfDestruct>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7152u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class KingHazmat(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Hazmat));
        Arena.Actors(Enemies((uint)OID.Dud));
    }

    protected override bool Pointless(uint oid) => oid is (uint)OID.Dud;
}
