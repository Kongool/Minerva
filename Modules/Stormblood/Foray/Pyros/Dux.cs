// Eureka Pyros, Dux (NM). Hand-written from one pull; BossmodReborn has no Pyros fights.
// Spark is a circle on the sheet but its omen is a ring: drawn 14 to 30, as BossmodReborn draws other Sparks with that
// omen. The hole is not measured.
// Plasma Drop weakens with distance; drawn as the full circles. Rake has no angle on the sheet: 120 degrees.
// The Matanga Castaways' Spin is drawn by PyrosField.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Dux;

public enum OID : uint
{
    Boss = 0x2490, // R6.0
    Helper = 0x256C, // R0.5
    Thundercloud = 0x256D, // R1.0
    Thunderball = 0x256E // R1.0
}

public enum AID : uint
{
    AutoAttack = 13428, // Boss->player, no cast, single-target
    SpindlyFinger = 13429, // Thundercloud->self, 2.7s cast, range 8 circle
    Howl = 13430, // Boss->self, 2.7s cast, range 12+R circle
    Spark = 13431, // Boss->self, 2.2s cast, range 14-30 donut
    PlasmaDrop = 13432, // Helper->self, 4.7s cast, range 30 circle, less the further from it
    Shock = 13433, // Thunderball->self, 2.7s cast, range 60+R width 5 rect
    LightningBolt = 13434, // Helper->self, 2.7s cast, range 6 circle
    Rake = 13435 // Boss->player, 3.2s cast, range 6+R cone
}

sealed class SpindlyFinger(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SpindlyFinger, 8f);
sealed class Howl(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Howl, 18f);
sealed class Spark(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Spark, new AOEShapeDonut(14f, 30f));
sealed class PlasmaDrop(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.PlasmaDrop, 30f);
sealed class Shock(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Shock, new AOEShapeRect(61f, 2.5f));
sealed class LightningBolt(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LightningBolt, 6f);
sealed class Rake(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Rake, new AOEShapeCone(12f, 60f.Degrees()));

sealed class DuxStates : StateMachineBuilder
{
    public DuxStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<SpindlyFinger>()
            .ActivateOnEnter<Howl>()
            .ActivateOnEnter<Spark>()
            .ActivateOnEnter<PlasmaDrop>()
            .ActivateOnEnter<Shock>()
            .ActivateOnEnter<LightningBolt>()
            .ActivateOnEnter<Rake>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7756u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Dux(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Thundercloud));
        Arena.Actors(Enemies((uint)OID.Thunderball));
    }
}
