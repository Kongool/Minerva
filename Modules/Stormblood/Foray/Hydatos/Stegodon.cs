// Eureka Hydatos, Stegodon (NM, R8.0). Written from the last 38s of one pull, 2026-12-12 17:02; BossmodReborn has
// only its name, and the cast-bar guess does not draw a charge.
//  - Siphon (4.0s, a cone in front, 40y, no damage) is followed 3.0s after it lands by Tusk Butt along the same line
//    with NO cast bar: a third of a circle, 10y from Stegodon's middle, and it kills -- 44,795 to 52,229 on all five
//    it hit, Korha from full (47,287). Korha had stepped out of the guess's Siphon to 53 degrees off the line at
//    9.9y and stood there. So Siphon's cast draws Tusk Butt too, held until it has landed, a little wider and longer
//    than the sheet (65 degrees a side, 11.5y): with a hitbox of 8 that is everything inside melee range in front.
//  - Siphon's own angle is not on the sheet; Korha at 53 degrees off was not hit by it, so a quarter circle.
//  - Tusk Charge (three ids seen, 3.0s and 4.0s): a line from Stegodon to the spot, 10 wide. Hits at 2.1y to 2.8y
//    off the line, misses from 5.1y.
//  - Trunk Tawse (2.0s): a cone 10y from its middle; it hit Korha 59 degrees off its line, so drawn as a half circle.
//  - Rock of Ages (3.0s): the sheet's circle of 5 at a spot. Rear (3.0s): 6y past its edge, 14y from the middle; its
//    cast was seen starting and the recording ended before it landed.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
using System;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Stegodon;

public enum OID : uint
{
    Boss = 0x2742, // R8.0
    Helper = 0x2743, // R0.5
    HydatosPrimelephas = 0x26AF // R4.0, the field's
}

public enum AID : uint
{
    AutoAttack = 15491, // Boss->player, no cast, single-target
    TrunkTawse = 14938, // Boss->self, 2.0s cast, range 10 cone
    TuskCharge1 = 14939, // Boss->location, 3.0s cast, width 10 charge
    TuskCharge2 = 14940, // Boss->location, 4.0s cast, width 10 charge
    TuskCharge3 = 14945, // Boss->location, 3.0s cast, width 10 charge
    TuskCharge4 = 14946, // not seen; the sheet's fourth of the same
    Siphon = 14941, // Boss->self, 4.0s cast, range 40 cone, no damage
    TuskButt = 14942, // Boss->self, no cast, range 10 120-degree cone, 3.0s after Siphon lands; kills
    Rear = 14953, // Boss->self, 3.0s cast, range 6+R circle
    RockOfAges = 14954 // Boss->location, 3.0s cast, range 5 circle
}

sealed class TrunkTawse(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TrunkTawse, new AOEShapeCone(10f, 90f.Degrees()));
sealed class TuskCharge1(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.TuskCharge1, 5f);
sealed class TuskCharge2(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.TuskCharge2, 5f);
sealed class TuskCharge3(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.TuskCharge3, 5f);
sealed class TuskCharge4(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.TuskCharge4, 5f);
sealed class Rear(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Rear, 14f);
sealed class RockOfAges(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RockOfAges, 5f);
sealed class Siphon(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Siphon, new AOEShapeCone(40f, 45f.Degrees()));

sealed class TuskButt(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.TuskButt)
{
    private const double AfterSiphon = 3d; // from Siphon landing to Tusk Butt, seen once: 2.96s
    private const double GivenUp = 3d;

    private static readonly AOEShapeCone Shape = new(11.5f, 65f.Degrees());
    private AOEInstance[] aoe = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (aoe.Length != 0 && (World.CurrentTime - aoe[0].Activation).TotalSeconds > GivenUp)
            aoe = [];
        return aoe;
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Siphon)
            aoe = [new(Shape, caster.Position, spell.Rotation, Module.CastFinishAt(spell, AfterSiphon))];
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.TuskButt)
            aoe = [];
    }
}

sealed class StegodonStates : StateMachineBuilder
{
    public StegodonStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<TrunkTawse>()
            .ActivateOnEnter<TuskCharge1>()
            .ActivateOnEnter<TuskCharge2>()
            .ActivateOnEnter<TuskCharge3>()
            .ActivateOnEnter<TuskCharge4>()
            .ActivateOnEnter<Rear>()
            .ActivateOnEnter<RockOfAges>()
            .ActivateOnEnter<Siphon>()
            .ActivateOnEnter<TuskButt>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8069u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Stegodon(WorldState ws, Actor primary) : EurekaNM(ws, primary);
