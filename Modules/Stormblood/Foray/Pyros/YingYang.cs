// Eureka Pyros, Ying-Yang (NM, R3.0). Written from one pull of 147s, 2026-12-10 19:14; BossmodReborn has no Pyros fights.
//  - Sadistic Attack (210 degrees) is drawn by PyrosField, which runs beside this module and has the measurements.
//  - Ravening Shadow follows each Sadistic Attack: a ring. The sheet has no hole for it and the guess drew 8. Toons stood
//    clear at 2.1y to 5.1y and one was hit at 12.0y, so the hole is somewhere between; drawn at 5, the most that is known
//    safe (a hole drawn too big is a toon standing in the hit).
//  - Bloodburst hit all 32 in reach, 20,742 at most.
//  - Dark: the sheet's circle of 5 at a spot, four casts, nobody hit.
//  - The Thunderstorm Sprites it calls (three, at its feet) only strike their target. The Pyros Hecteyes around it are the
//    field's: Soaking Wet, Rosa and Xia each died to a Hecteyes strike of 24,000 to 29,000 (action 13622) while already
//    down 14,000 from the first Sadistic Attack, not to Ying-Yang itself.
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
