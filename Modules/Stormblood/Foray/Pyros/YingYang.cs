// Eureka Pyros, Ying-Yang (NM, R3.0). Written from one pull; BossmodReborn has no Pyros fights.
// Sadistic Attack (210 degrees) is drawn by PyrosField.
// Ravening Shadow's ring has no hole on the sheet: drawn at 5y, the most known safe (a hit was seen at 12y).
// The Pyros Hecteyes around it are the field's; their strike kills a toon already hurt by Sadistic Attack.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.YingYang;

public enum OID : uint
{
    Boss = 0x2493, // R3.0
    ThunderstormSprite = 0x24B7 // R0.8
}

public enum AID : uint
{
    AutoAttack = 13320, // Boss->player, no cast, single-target
    SadisticAttack = 13322, // Boss->self, 3.7s cast, range 30+R 210-degree cone
    RaveningShadow = 13325, // Boss->self, 5.7s cast, range 5-30 donut
    Bloodburst = 13349, // Boss->self, 3.7s cast, raidwide
    Dark1 = 13350, // Boss->location, 2.7s cast, range 5 circle
    Dark2 = 13351 // Boss->location, 2.7s cast, range 5 circle
}

sealed class RaveningShadow(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RaveningShadow, new AOEShapeDonut(5f, 30f));
sealed class Bloodburst(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.Bloodburst);
sealed class Dark(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.Dark1, (uint)AID.Dark2], 5f);

sealed class YingYangStates : StateMachineBuilder
{
    public YingYangStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<RaveningShadow>()
            .ActivateOnEnter<Bloodburst>()
            .ActivateOnEnter<Dark>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7763u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class YingYang(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.ThunderstormSprite));
    }
}
