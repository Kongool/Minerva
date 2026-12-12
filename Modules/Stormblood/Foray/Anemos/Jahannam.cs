// Eureka Anemos, Jahannam (NM, R2.4). Written from one pull of 8s, 2026-11-17 20:42; BossmodReborn has no Anemos fights.
//  - It died in 8s having only struck its target. Whatever else it casts is the cast-bar guess's, until a longer pull.
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.Jahannam;

public enum OID : uint
{
    Boss = 0x217D // R2.4
}

public enum AID : uint
{
    AutoAttack = 10964 // Boss->player, no cast, single-target
}

sealed class JahannamStates : StateMachineBuilder
{
    public JahannamStates(ModuleBase module) : base(module)
    {
        // nothing of its own to draw yet: the cast-bar guess plays it (EurekaNM), and the module holds the fight
        TrivialPhase();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7158u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Jahannam(WorldState ws, Actor primary) : EurekaNM(ws, primary);
