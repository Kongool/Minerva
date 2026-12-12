// Eureka Pagos, Voretooth (NM, R3.8). Written from two pulls of 93s and 69s, 2026-11-17 20:59 and 21:01; BossmodReborn has no Pagos fights.
//  - Its three cones and Heavy Scrapline's clock are drawn by PagosField, which runs beside this module and has the
//    measurements; they are named here so the cast-bar guess does not draw them a second time from the sheet.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.Voretooth;

public enum OID : uint
{
    Boss = 0x23CB // R3.8
}

public enum AID : uint
{
    AutoAttack = 11881, // Boss->player, no cast, single-target
    FrozenMist = 11883, // Boss->self, 3.7s cast, range 40+R 90-degree cone
    Buffet = 11884, // Boss->self, 3.7s cast, range 8+R 120-degree cone
    HeavyToss = 11885, // Boss->self, 3.7s cast, range 15 120-degree cone
    HeavyScrapline = 11886 // Boss->self, no cast, range 11 circle
}

sealed class VoretoothStates : StateMachineBuilder
{
    public VoretoothStates(ModuleBase module) : base(module)
    {
        // nothing of its own to draw yet: the cast-bar guess plays it (EurekaNM), and the module holds the fight
        TrivialPhase();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7533u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Voretooth(WorldState ws, Actor primary) : EurekaNM(ws, primary);
