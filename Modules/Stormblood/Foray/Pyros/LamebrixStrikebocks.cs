// Eureka Pyros, Lamebrix Strikebocks (NM, R1.75). Written from one pull of 52s, 2026-12-10 19:03; BossmodReborn has no Pyros fights.
//  - Plannyplot and the Gobspin Whooshdrops that follows it are drawn by PyrosField, which runs beside this module.
//  - The two Dazzletype Magitek Vangobs come 16s in and outlive him; their casts are the sheet's. This module ends when
//    Lamebrix dies, and what is left of them is the cast-bar guess's.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.LamebrixStrikebocks;

public enum OID : uint
{
    Boss = 0x248C, // R1.75
    DazzletypeMagitekVangob = 0x2587 // R2.1
}

public enum AID : uint
{
    AutoAttack = 13484, // Boss->player, no cast, single-target
    GobspinWhooshdrops = 13535, // Boss->self, no cast, 1.2s after Plannyplot, range 8+R circle
    Plannyplot = 13541, // Boss->self, 3.7s cast, single-target
    DrillCannons = 13544, // DazzletypeMagitekVangob->self, 2.7s cast, range 30+R width 5 rect
    BombSpread = 13545 // DazzletypeMagitekVangob->location, 2.7s cast, range 6 circle
}

sealed class DrillCannons(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DrillCannons, new AOEShapeRect(32.1f, 2.5f));
sealed class BombSpread(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BombSpread, 6f);

sealed class LamebrixStrikebocksStates : StateMachineBuilder
{
    public LamebrixStrikebocksStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<DrillCannons>()
            .ActivateOnEnter<BombSpread>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7748u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class LamebrixStrikebocks(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.DazzletypeMagitekVangob));
    }
}
