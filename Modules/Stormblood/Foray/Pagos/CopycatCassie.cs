// Eureka Pagos, Copycat Cassie (NM). Hand-written from one pull; BossmodReborn has no Pagos fights.
// Shapes are the sheet's; only Miasmic Breath's circle of 8 has been checked against hits.
using Minerva;

namespace Minerva.Stormblood.Foray.Pagos.CopycatCassie;

public enum OID : uint
{
    Boss = 0x23C7, // R6.875
    Helper = 0x23CA, // R0.5
    Anila = 0x23D7, // R2.16
    FoulApa = 0x23D8 // R3.6
}

public enum AID : uint
{
    AutoAttack = 11799, // Boss->player, no cast, single-target
    Griplash = 11800, // Boss->player, 4.7s cast, single-target
    ExtensibleTendrils = 11801, // Boss->self, 4.7s cast, range 32+R width 7 cross
    MiasmicBreathVisual = 11804, // Boss->self, 2.7s cast, single-target
    MiasmicBreath = 11805, // Helper->self, 2.7s cast, range 8 circle
    ChillingVapor = 11808, // Boss->self, 2.7s cast, raidwide
    AncientAero = 11861, // Anila->self, 2.7s cast, range 40+R width 8 rect
    WaterIII = 11862 // FoulApa->location, 2.7s cast, range 8 circle
}

sealed class ExtensibleTendrils(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ExtensibleTendrils, new AOEShapeCross(38.875f, 3.5f));
sealed class MiasmicBreath(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MiasmicBreath, 8f);
sealed class ChillingVapor(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.ChillingVapor);
sealed class AncientAero(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.AncientAero, new AOEShapeRect(42.16f, 4f));
sealed class WaterIII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WaterIII, 8f);

sealed class CopycatCassieStates : StateMachineBuilder
{
    public CopycatCassieStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ExtensibleTendrils>()
            .ActivateOnEnter<MiasmicBreath>()
            .ActivateOnEnter<ChillingVapor>()
            .ActivateOnEnter<AncientAero>()
            .ActivateOnEnter<WaterIII>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 581u, NameID = 7505u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class CopycatCassie(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Anila));
        Arena.Actors(Enemies((uint)OID.FoulApa));
    }
}
