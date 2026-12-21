// Eureka Pyros, Penthesilea (NM). Hand-written from one pull; BossmodReborn has no Pyros fights.
// Dramatic Flare and Center of Convection are drawn by PyrosField.
// Thrown Kiss lands on the player it is cast on: a circle on that player to keep out of.
// Not covered: what the Embers do with no cast bar when their Mutation ends (Ungentle Breeze, Moth to the Flame).
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Penthesilea;

public enum OID : uint
{
    Boss = 0x2486, // R5.2
    Helper = 0x2555, // R0.5
    Helper2 = 0x2556, // R0.5
    CrimsonEmber = 0x2551, // R1.0
    CobaltEmber = 0x2552 // R1.0
}

public enum AID : uint
{
    AutoAttack = 13272, // Boss->player, no cast, single-target
    DramaticFlare = 13277, // Boss->player, 4.7s cast, range 8 circle on that player
    CenterOfConvection = 13278, // Boss->self, 2.7s cast, range 6-60 donut
    BurningLover = 13279, // Helper2->location, 4.2s cast, range 8 circle
    RainOfIreVisual = 13280, // Boss->self, 2.7s cast, single-target
    RainOfIre = 13281, // Helper->location, 3.7s cast, range 12 circle
    FireFlies = 13282, // Boss->self, 2.7s cast; calls the Embers
    MutationCrimson = 13284, // CrimsonEmber->self, 23.7s cast
    MutationCobalt = 13285, // CobaltEmber->self, 23.7s cast
    TonguesOfFlame = 13286, // Boss->self, 3.7s cast, range 40+R width 6 rect
    ThrownKiss = 13288, // Boss->player, 4.7s cast, range 5 circle on that player
    MothToTheFlame = 13289, // CobaltEmber->self, no cast, after Mutation
    UngentleBreeze = 13290 // CrimsonEmber->self, no cast, after Mutation
}

sealed class BurningLover(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BurningLover, 8f);
sealed class RainOfIre(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RainOfIre, 12f);
sealed class TonguesOfFlame(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TonguesOfFlame, new AOEShapeRect(45.2f, 3f));
sealed class ThrownKiss(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.ThrownKiss, 5f);

sealed class PenthesileaStates : StateMachineBuilder
{
    public PenthesileaStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BurningLover>()
            .ActivateOnEnter<RainOfIre>()
            .ActivateOnEnter<TonguesOfFlame>()
            .ActivateOnEnter<ThrownKiss>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7731u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Penthesilea(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.CrimsonEmber));
        Arena.Actors(Enemies((uint)OID.CobaltEmber));
    }
}
