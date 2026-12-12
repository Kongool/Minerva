// Eureka Pyros, Flauros (NM, R4.2). Written from one pull of 14s, 2026-12-07 19:17; BossmodReborn has no Pyros fights.
//  - Wild Charge: the sheet's line (hit 3.5y to the side, missed at 6.3y).
//  - Electrification: cast on a player; drawn as a circle on them to keep out of. It never landed in the pull.
//  - Not drawn: Erratic Blaster, which reached all 15 in the fight for no damage; what it leaves is not known.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Flauros;

public enum OID : uint
{
    Boss = 0x248E // R4.2
}

public enum AID : uint
{
    Electrification = 13407, // Boss->player, 4.7s cast, range 5 circle on that player
    WildCharge = 13409, // Boss->self, 2.7s cast, range 30+R width 10 rect
    ErraticBlaster = 13410 // Boss->self, 3.7s cast, hits everyone for no damage
}

sealed class Electrification(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.Electrification, 5f);
sealed class WildCharge(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WildCharge, new AOEShapeRect(34.2f, 5f));

sealed class FlaurosStates : StateMachineBuilder
{
    public FlaurosStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Electrification>()
            .ActivateOnEnter<WildCharge>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7753u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Flauros(WorldState ws, Actor primary) : EurekaNM(ws, primary);
