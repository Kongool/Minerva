// Eureka Pyros, Dux (NM, R6.0). Written from one pull of 71s, 2026-12-10 18:57; BossmodReborn has no Pyros fights.
//  - Spark: the sheet calls it a circle of 24 from its edge, 30 from its middle (hit at 27.1y, missed at 29.9y). Its
//    telegraph is a ring (omen gl_sircle_3014), and BossmodReborn draws the two other Sparks with that omen (Sugriva,
//    Gymnasiou Pithekos) as a ring of 14 to 30; so is this one. Nobody of ours stood nearer than 22.9y in three casts,
//    so the hole is not measured here. With a 2.2s cast it is also the only place a melee toon can reach.
//  - Plasma Drop: two helpers 8y apart, 30y each, and it weakens with distance (Grakur 9,378 at 13.9y, Xia 3,011 at
//    28.2y). Miso'rry died to the pair. Drawn as the full circles: there is ground outside both, and running that way
//    is right even for a toon that will not get out.
//  - Rake: a cone at its target, no angle on the sheet; drawn at 120 degrees.
//  - Matanga Castaways wander into this fight; their Spin is drawn by PyrosField.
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
