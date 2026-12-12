// Eureka Pagos, Mindertaur (NM, R3.64). Written from two pulls of 37s and 44s, 2026-12-05 18:48 and 2026-12-06 19:20; BossmodReborn has no Pagos fights.
//  - Mindertaur and Eldertaur are one fight; this loads on Mindertaur and ends with it.
//  - Mow: the sheet's 120-degree cone from each (eight casts, nobody of ours in one).
//  - Not drawn: Blood Brother, a 7.7s cast by each that never landed in three pulls; what it does is not known.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.Mindertaur;

public enum OID : uint
{
    Boss = 0x23A1, // R3.64
    Eldertaur = 0x23A0 // R2.52
}

public enum AID : uint
{
    AutoAttack = 11606, // Boss->player, no cast, single-target
    AutoAttackEldertaur = 11600, // Eldertaur->player, no cast, single-target
    BloodBrotherEldertaur = 11601, // Eldertaur->self, 7.7s cast, range 6 circle on the sheet
    MowEldertaur = 11604, // Eldertaur->self, 2.7s cast, range 10+R 120-degree cone
    BloodBrother = 11607, // Boss->self, 7.7s cast, range 6 circle on the sheet
    Mow = 11610 // Boss->self, 2.7s cast, range 10+R 120-degree cone
}

sealed class Mow(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Mow, new AOEShapeCone(13.64f, 60f.Degrees()));
sealed class MowEldertaur(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MowEldertaur, new AOEShapeCone(12.52f, 60f.Degrees()));

sealed class MindertaurStates : StateMachineBuilder
{
    public MindertaurStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Mow>()
            .ActivateOnEnter<MowEldertaur>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7515u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Mindertaur(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Eldertaur));
    }
}
