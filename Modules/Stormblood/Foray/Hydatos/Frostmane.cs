// Eureka Hydatos, Frostmane (NM). Written from two pulls, 2026-12-12: the last 24s of one (16:28) and a whole one of
// 54s (21:01). BossmodReborn has only its name, and the cast-bar guess does not draw a charge.
// It starts at R4.6 with the plain set; Build Up (3.7s, once, at 33s) grows it to R6.6 and every move after is the
// bigger one: Ripper Claw -> Big Ripper Claw, Tail Smash -> Heavy Tail Smash, Tail Swing -> Heavy Tail Swing,
// Head Down -> Brutal Beast Charge. The circles are sized by the hitbox it has for that set, not the live one.
//  - Head Down (3.2s): a charge from Frostmane to a spot, 9 wide on the sheet. It hit four of ours standing 1.8y to
//    4.4y off the line (2,854 to 8,153) and missed at 8.4y; nothing was drawn. Half a yalm wider than the sheet,
//    because the widest hit was at the sheet's edge.
//  - Brutal Beast Charge (3.2s): the same after Build Up, 14 wide on the sheet. 29,916 on Saar 5.0y off the line,
//    22,879 on Xia, 33,367 on Think Twice, who died of it from full. Half a yalm wider too.
//    Both are drawn 2y past the spot: Think Twice was hit 0.3y short of it and nobody of ours has stood just beyond,
//    so where it stops is not measured.
//  - Tail Smash / Heavy Tail Smash: a cone BEHIND it. The cast's own rotation is already its back (-139.1 where it
//    faced 40.9), so it is drawn along the cast. The plain one's omen is a quarter circle; the heavy one has no omen,
//    our toons stood 58 to 70 degrees off it at 8y and were missed, so a quarter circle as well.
//  - Tail Swing / Heavy Tail Swing: a circle 8 / 12 past its edge (12.6 / 18.6 from the middle); eleven strangers
//    hit by each, ours missed the heavy one at 19.7y.
//  - Ripper Claw / Big Ripper Claw: a cone in front, 10 / 16 from the middle. The plain one's omen is a quarter
//    circle. The big one has no omen and nobody of ours was near its front (136 degrees off and more), so it is
//    drawn wide, a third of a circle.
// None of the cones or circles has hit a toon of ours in either pull.
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Frostmane;

public enum OID : uint
{
    Boss = 0x2761 // R4.6, R6.6 after Build Up
}

public enum AID : uint
{
    AutoAttack = 15495, // Boss->player, no cast, single-target
    RipperClaw = 15336, // Boss->self, 3.2s cast, range 10 90-degree cone in front
    TailSmash = 15337, // Boss->self, 3.2s cast, range 12 90-degree cone behind (the cast's rotation is its back)
    TailSwing = 15338, // Boss->self, 3.2s cast, range 8+R circle
    HeadDown = 15339, // Boss->location, 3.2s cast, width 9 charge
    Bloodboil = 15340, // Boss->self, no cast, a buff 1.3s after Build Up
    BigRipperClaw = 15341, // Boss->self, 3.2s cast, range 16 cone in front
    HeavyTailSmash = 15342, // Boss->self, 3.2s cast, range 18 cone behind (the cast's rotation is its back)
    HeavyTailSwing = 15343, // Boss->self, 3.2s cast, range 12+R circle
    BuildUp = 15347, // Boss->self, 3.7s cast, it grows
    BrutalBeastCharge = 15478 // Boss->location, 3.2s cast, width 14 charge
}

sealed class RipperClaw(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RipperClaw, new AOEShapeCone(10f, 45f.Degrees()));
sealed class TailSmash(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TailSmash, new AOEShapeCone(12f, 45f.Degrees()));
sealed class TailSwing(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TailSwing, 12.6f);
sealed class HeadDown(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.HeadDown, 5f, extraLengthFront: 2f);
sealed class BrutalBeastCharge(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.BrutalBeastCharge, 7.5f, extraLengthFront: 2f);
sealed class BigRipperClaw(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BigRipperClaw, new AOEShapeCone(16f, 60f.Degrees()));
sealed class HeavyTailSmash(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HeavyTailSmash, new AOEShapeCone(18f, 45f.Degrees()));
sealed class HeavyTailSwing(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HeavyTailSwing, 18.6f);

sealed class FrostmaneStates : StateMachineBuilder
{
    public FrostmaneStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<RipperClaw>()
            .ActivateOnEnter<TailSmash>()
            .ActivateOnEnter<TailSwing>()
            .ActivateOnEnter<HeadDown>()
            .ActivateOnEnter<BrutalBeastCharge>()
            .ActivateOnEnter<BigRipperClaw>()
            .ActivateOnEnter<HeavyTailSmash>()
            .ActivateOnEnter<HeavyTailSwing>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8072u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Frostmane(WorldState ws, Actor primary) : EurekaNM(ws, primary);
