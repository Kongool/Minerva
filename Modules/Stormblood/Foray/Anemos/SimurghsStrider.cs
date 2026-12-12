// Eureka Anemos, Simurgh's Strider (NM, R6.0). Written from one pull of 33s, 2026-11-16 22:12; BossmodReborn has no Anemos fights.
//  - Giga Scream: the sheet's circle of 8 from its middle (one cast; it hit 18 strangers, whose positions recordings do
//    not keep, so the size is not held against anything).
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.SimurghsStrider;

public enum OID : uint
{
    Boss = 0x2123 // R6.0
}

public enum AID : uint
{
    AutoAttack = 10843, // Boss->player, no cast, single-target
    DreadDive = 10750, // Boss->player, no cast, single-target
    GigaScream = 10751 // Boss->self, 3.2s cast, range 8 circle
}

sealed class GigaScream(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.GigaScream, 8f);

sealed class SimurghsStriderStates : StateMachineBuilder
{
    public SimurghsStriderStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<GigaScream>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7148u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class SimurghsStrider(WorldState ws, Actor primary) : EurekaNM(ws, primary);
