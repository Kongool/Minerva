// Eureka Pagos, Ash Dragon (NM). Hand-written from one pull; BossmodReborn has no Pagos fights.
// Lithic Breath has no angle on the sheet and hit nobody: drawn at 120 degrees.
// The Look is a cone in front with no cast bar.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.AshDragon;

public enum OID : uint
{
    Boss = 0x2397 // R6.5
}

public enum AID : uint
{
    AutoAttack = 11575, // Boss->player, no cast, single-target
    LithicBreath = 11576, // Boss->self, 4.7s cast, range 25+R cone
    TheLook = 11577, // Boss->self, no cast, range 6+R 120-degree cone
    TailDrive = 11578 // Boss->self, 2.7s cast, range 30+R 90-degree cone
}

sealed class LithicBreath(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LithicBreath, new AOEShapeCone(31.5f, 60f.Degrees()));
sealed class TailDrive(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TailDrive, new AOEShapeCone(36.5f, 45f.Degrees()));
sealed class TheLook(ModuleBase module) : UncastCleave(module, (uint)AID.TheLook, new AOEShapeCone(13f, 60f.Degrees()), 0d);

sealed class AshDragonStates : StateMachineBuilder
{
    public AshDragonStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<LithicBreath>()
            .ActivateOnEnter<TailDrive>()
            .ActivateOnEnter<TheLook>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7520u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class AshDragon(WorldState ws, Actor primary) : EurekaNM(ws, primary);
