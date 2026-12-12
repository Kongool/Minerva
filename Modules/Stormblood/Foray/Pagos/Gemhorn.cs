// Eureka Pagos, Gemhorn (NM, R4.0). Written from one pull of 33s, 2026-12-05 19:27; BossmodReborn has no Pagos fights.
//  - A FATE's boss rather than a notorious monster proper; treated the same.
//  - Spinkick: the sheet's half circle of 8 from its middle, once at 3.7s and three more at 1.7s; nobody of ours in one.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.Gemhorn;

public enum OID : uint
{
    Boss = 0x23DF // R4.0
}

public enum AID : uint
{
    AutoAttack = 12171, // Boss->player, no cast, single-target
    Spinkick = 12172, // Boss->self, 3.7s cast, range 8 180-degree cone
    SpinkickRepeat = 12173 // Boss->self, 1.7s cast, range 8 180-degree cone
}

sealed class Spinkick(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.Spinkick, (uint)AID.SpinkickRepeat], new AOEShapeCone(8f, 90f.Degrees()));

sealed class GemhornStates : StateMachineBuilder
{
    public GemhornStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Spinkick>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7531u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Gemhorn(WorldState ws, Actor primary) : EurekaNM(ws, primary);
