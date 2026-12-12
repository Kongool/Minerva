// Eureka Hydatos, Frostmane (NM, R6.6). Written from the last 24s of one pull, 2026-12-12 16:28; BossmodReborn has
// only its name. Three casts were seen, each once, and none hit a toon of ours, so the shapes are the sheet's:
//  - Heavy Tail Smash: a cone BEHIND it. The cast's own rotation is already its back (45.7 where it faced -134.3), so
//    it is drawn along the cast. The sheet has no angle; our toons stood 58 to 70 degrees off it at 8y and were
//    missed, so a quarter circle.
//  - Heavy Tail Swing: a circle 12 past its edge (18.6 from the middle); eleven strangers hit, ours missed at 19.7y.
//  - Big Ripper Claw: a cone in front, 16 from the middle. No angle on the sheet and nobody of ours near its front
//    (136 degrees off and more), so drawn wide, a third of a circle.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Frostmane;

public enum OID : uint
{
    Boss = 0x2761 // R6.6
}

public enum AID : uint
{
    AutoAttack = 15495, // Boss->player, no cast, single-target
    BigRipperClaw = 15341, // Boss->self, 3.5s cast, range 16 cone in front
    HeavyTailSmash = 15342, // Boss->self, 3.5s cast, range 18 cone behind (the cast's rotation is its back)
    HeavyTailSwing = 15343 // Boss->self, 3.5s cast, range 12+R circle
}

sealed class BigRipperClaw(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BigRipperClaw, new AOEShapeCone(16f, 60f.Degrees()));
sealed class HeavyTailSmash(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HeavyTailSmash, new AOEShapeCone(18f, 45f.Degrees()));
sealed class HeavyTailSwing(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HeavyTailSwing, 18.6f);

sealed class FrostmaneStates : StateMachineBuilder
{
    public FrostmaneStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BigRipperClaw>()
            .ActivateOnEnter<HeavyTailSmash>()
            .ActivateOnEnter<HeavyTailSwing>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8072u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Frostmane(WorldState ws, Actor primary) : EurekaNM(ws, primary);
