// Eureka Hydatos, Leuke (NM). Hand-written from two pulls; BossmodReborn has only its name.
// Mean Thrash's cast already faces backwards, so it is drawn along the cast.
// Nectar Refill has Sweet Nectar's shapes (a third of a circle in front, half circles to the sides); the sheet calls
// each a quarter circle.
// Not covered: Main Trap (one player, no damage); Fermata is left to the cast-bar guess.
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Leuke;

public enum OID : uint
{
    Boss = 0x273C // R6.0
}

public enum AID : uint
{
    AutoAttack = 14915, // Boss->player, no cast, single-target
    MainTrap = 14908, // Boss->player, 2.7s cast, single-target
    SweetNectarFront = 14909, // Boss->self, 2.7s cast, range 30+R 120-degree cone
    SweetNectarSide1 = 14910, // Boss->self, 2.7s cast, range 30+R 180-degree cone, 135 degrees off its facing
    SweetNectarSide2 = 14911, // Boss->self, 2.7s cast, range 30+R 180-degree cone, 135 degrees off the other way
    Dissever = 14914, // Boss->self, 2.7s cast, range 6+R 90-degree cone
    NectarRefillFront = 14916, // Boss->self, 2.7s cast, range 30+R 120-degree cone
    NectarRefillSide1 = 14917, // Boss->self, 2.7s cast, range 30+R 180-degree cone, 135 degrees off its facing
    NectarRefillSide2 = 14918, // Boss->self, 2.7s cast, range 30+R 180-degree cone, 135 degrees off the other way
    MeanThrash = 14944 // Boss->self, 2.7s cast, range 6+R 120-degree cone behind (the cast's rotation is its back)
}

sealed class SweetNectarFront(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SweetNectarFront, new AOEShapeCone(36f, 60f.Degrees()));
sealed class SweetNectarSide1(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SweetNectarSide1, new AOEShapeCone(36f, 90f.Degrees()));
sealed class SweetNectarSide2(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SweetNectarSide2, new AOEShapeCone(36f, 90f.Degrees()));
sealed class NectarRefillFront(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.NectarRefillFront, new AOEShapeCone(36f, 60f.Degrees()));
sealed class NectarRefillSide1(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.NectarRefillSide1, new AOEShapeCone(36f, 90f.Degrees()));
sealed class NectarRefillSide2(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.NectarRefillSide2, new AOEShapeCone(36f, 90f.Degrees()));
sealed class Dissever(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Dissever, new AOEShapeCone(12f, 45f.Degrees()));
sealed class MeanThrash(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MeanThrash, new AOEShapeCone(12f, 60f.Degrees()));

sealed class LeukeStates : StateMachineBuilder
{
    public LeukeStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<SweetNectarFront>()
            .ActivateOnEnter<SweetNectarSide1>()
            .ActivateOnEnter<SweetNectarSide2>()
            .ActivateOnEnter<NectarRefillFront>()
            .ActivateOnEnter<NectarRefillSide1>()
            .ActivateOnEnter<NectarRefillSide2>()
            .ActivateOnEnter<Dissever>()
            .ActivateOnEnter<MeanThrash>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8068u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Leuke(WorldState ws, Actor primary) : EurekaNM(ws, primary);
