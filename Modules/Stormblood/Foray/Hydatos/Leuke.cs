// Eureka Hydatos, Leuke (NM, R6.0). Written from one pull of 40s, 2026-12-12 21:15, and a second of 90s at 23:29;
// BossmodReborn has only its name. Shapes are the sheet's and its omen's unless a line below says what was measured.
//  - Mean Thrash (2.7s): a cone BEHIND it, a third of a circle, 6 past its edge. The cast's own rotation is already
//    its back (-137.8 where it faced 42.2), so it is drawn along the cast.
//  - Sweet Nectar, three casts 5s apart: a third of a circle in front (no damage seen), then two half circles, each
//    turned 135 degrees off its facing, one to each side. The third took 50,717 off a stranger. 30 past its edge.
//  - Dissever (2.7s): a quarter circle in front, 6 past its edge.
//  - Main Trap (2.7s, on a player): hit only that player, for nothing; left alone.
//  - Nectar Refill, three casts 5s apart from 52s (second pull): Sweet Nectar again under other ids, and no omen on
//    the sheet, which calls each a quarter circle -- so the guess drew a quarter, and the two side casts hit seven of
//    ours for 9,000 to 22,000. Measured: 14917 turned +135 degrees off its facing hit at 57 to 79 degrees off the
//    cast's own direction and missed at 97 and 126; 14918, turned -135, hit at 54 to 76 and missed at 142 to 155:
//    half circles. 14916, straight ahead, hit nobody at 70 degrees and wider: drawn as Sweet Nectar's third. Reach:
//    hit at 28y, not at 37y (30 past its edge). The order was side, front, other side.
//  - Fermata (5.2s, 20y round a spot 18y from it): the guess draws it and all eight walked out to 21y; hit nobody.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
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
