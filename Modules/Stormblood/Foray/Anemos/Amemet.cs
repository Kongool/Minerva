// Eureka Anemos, Amemet (NM, R4.9). Written from one pull of 14s, 2026-11-16 21:06; BossmodReborn has no Anemos fights.
//  - Razor Scales: the sheet's 60-degree cone (hit at up to 23 degrees off the cast, 17.7y to 27.8y out; missed from 39).
//  - Its cast is 1.7s: a toon in front when it starts is hit.
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.Amemet;

public enum OID : uint
{
    Boss = 0x2165 // R4.9
}

public enum AID : uint
{
    AutoAttack = 10844, // Boss->player, no cast, single-target
    Expulse = 10845, // Boss->player, no cast, single-target
    RazorScales = 10846, // Boss->self, 1.7s cast, range 40+R 60-degree cone
    Overbite = 10847 // Boss->player, no cast, single-target
}

sealed class RazorScales(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RazorScales, new AOEShapeCone(44.9f, 30f.Degrees()));

sealed class AmemetStates : StateMachineBuilder
{
    public AmemetStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<RazorScales>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7171u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Amemet(WorldState ws, Actor primary) : EurekaNM(ws, primary);
