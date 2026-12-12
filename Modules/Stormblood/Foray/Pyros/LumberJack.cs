// Eureka Pyros, Lumber Jack (NM, R3.3). Written from one pull of 89s, 2026-12-10 20:47; BossmodReborn has no Pyros fights.
//  - Orogeny: the middle, then the ring round it, then the outer ring, 4s apart, each its own 2.7s cast from a helper.
//  - The rings' holes are the omens' (gl_sircle_2010, gl_sircle_3020); the sheet carries none and the guess had 5 and 8.
//  - The middle ring agrees: hit at 14.7y to 18.2y, missed at 4.7y and at 20.1y. The centre hit at 7.7y, missed at 11.4y.
//  - Subsidence: the boss's cast names no ground and a helper hits everyone just after (13,471 at most).
//  - The Weeping Willow that comes before him in the same FATE has no module.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.LumberJack;

public enum OID : uint
{
    Boss = 0x248D, // R3.3
    Helper = 0x2583, // R0.5
    OrogenyHelper = 0x2584, // R0.5
    SobbingSapling = 0x257C // R0.75
}

public enum AID : uint
{
    AutoAttack = 13485, // Boss->player, no cast, single-target
    Mildew = 13489, // SobbingSapling->self, 3.7s cast, range 6 circle
    Subsidence = 13499, // Helper->self, no cast, raidwide
    OrogenyOuter = 13501, // OrogenyHelper->self, 2.7s cast, range 20-30 donut
    OrogenyMiddle = 13502, // OrogenyHelper->self, 2.7s cast, range 10-20 donut
    OrogenyCentre = 13503, // OrogenyHelper->self, 2.7s cast, range 10 circle
    RhinoAttack = 13504, // Boss->player, 3.7s cast, single-target
    RhinoAttackRepeat = 13505, // Boss->player, no cast, single-target
    RhinoGuard = 13506, // Boss->self, 2.7s cast, single-target
    RhinoWrecker = 13507, // Boss->self, 2.2s cast, range 20+R width 5 rect
    SubsidenceVisual = 13508, // Boss->self, 3.7s cast, single-target
    Orogeny = 13524 // Boss->self, 3.7s cast, single-target
}

sealed class Mildew(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Mildew, 6f);
sealed class Subsidence(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.SubsidenceVisual);
sealed class OrogenyOuter(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.OrogenyOuter, new AOEShapeDonut(20f, 30f));
sealed class OrogenyMiddle(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.OrogenyMiddle, new AOEShapeDonut(10f, 20f));
sealed class OrogenyCentre(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.OrogenyCentre, 10f);
sealed class RhinoWrecker(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RhinoWrecker, new AOEShapeRect(23.3f, 2.5f));

sealed class LumberJackStates : StateMachineBuilder
{
    public LumberJackStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Mildew>()
            .ActivateOnEnter<Subsidence>()
            .ActivateOnEnter<OrogenyOuter>()
            .ActivateOnEnter<OrogenyMiddle>()
            .ActivateOnEnter<OrogenyCentre>()
            .ActivateOnEnter<RhinoWrecker>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7750u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class LumberJack(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.SobbingSapling));
    }
}
