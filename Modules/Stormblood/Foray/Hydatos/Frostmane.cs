// Eureka Hydatos, Frostmane (NM). Hand-written from two pulls; BossmodReborn has only its name.
// Build Up grows it from R4.6 to R6.6 and swaps every move for a bigger one; the circles use that set's hitbox.
// The charges are half a yalm wider than the sheet (hits reached its edge) and 2y longer (their end is not measured).
// The Tail Smash casts already face backwards, so they are drawn along the cast.
// The heavy cones have no omen: Heavy Tail Smash is drawn a quarter circle, Big Ripper Claw a third.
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
