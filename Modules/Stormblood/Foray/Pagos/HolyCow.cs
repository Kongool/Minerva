// Eureka Pagos, Holy Cow (NM, R7.42). Written from one pull of 28s, 2026-12-06 19:25; BossmodReborn has no Pagos fights.
//  - Ancient Holy is a 29.7s cast the pull never saw the end of (it died at 28s); what it does is not known, and a
//    circle of 40 leaves nowhere to go anyway.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.HolyCow;

public enum OID : uint
{
    Boss = 0x23C3 // R7.42
}

public enum AID : uint
{
    AutoAttack = 11717, // Boss->player, no cast, single-target
    AncientHolyVisual = 11726, // Boss->self, 4.7s cast, single-target
    AncientHoly = 11728 // Boss->self, 29.7s cast, range 40 circle
}

sealed class HolyCowStates : StateMachineBuilder
{
    public HolyCowStates(ModuleBase module) : base(module)
    {
        // nothing of its own to draw yet: the cast-bar guess plays it (EurekaNM), and the module holds the fight
        TrivialPhase();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7499u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class HolyCow(WorldState ws, Actor primary) : EurekaNM(ws, primary);
