// Eureka Anemos, Number (NM, R3.75). Written from one pull of 89s, 2026-11-16 20:44; BossmodReborn has no Anemos fights.
//  - Eerie Soundwave: the sheet's circle of 6 (one cast, nobody of ours in it).
//  - The Void Garm's Dragon's Voice is a ring and is drawn by AnemosField, which runs beside this module.
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.Number;

public enum OID : uint
{
    Boss = 0x217E, // R3.75
    VoidCrack = 0x217F, // R3.0
    VoidCrack2 = 0x21ED, // R3.0
    VoidGarm = 0x21EC // R3.7
}

public enum AID : uint
{
    AutoAttack = 10963, // Boss->player, no cast, single-target
    VoidCall = 10958, // Boss->self, 4.7s cast, single-target; opens a Void Crack
    VoidCallCrack = 10959, // VoidCrack->self, 19.7s cast, single-target; the Void Garm comes out of it
    BigHug = 10960, // Boss->player, no cast, single-target
    EerieSoundwave = 10961 // Boss->self, 2.7s cast, range 6 circle
}

sealed class EerieSoundwave(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.EerieSoundwave, 6f);

sealed class NumberStates : StateMachineBuilder
{
    public NumberStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<EerieSoundwave>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7160u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Number(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.VoidCrack));
        Arena.Actors(Enemies((uint)OID.VoidCrack2));
        Arena.Actors(Enemies((uint)OID.VoidGarm));
    }
}
