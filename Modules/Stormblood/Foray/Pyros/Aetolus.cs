// Eureka Pyros, Aetolus (NM, R4.0). Written from one pull of 42s, 2026-12-10 20:31; BossmodReborn has no Pyros fights.
//  - Shapes are the sheet's; no toon of ours was hit by any of them.
//  - Levinspitter is cast on a player and hit the 17 standing with them for 3,063 at most; drawn as a circle on that
//    player to keep out of. If it turns out to be shared it should be a stack instead.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Aetolus;

public enum OID : uint
{
    Boss = 0x248F, // R4.0
    Thunderhead = 0x259C // R1.0
}

public enum AID : uint
{
    AutoAttack = 13486, // Boss->player, no cast, single-target
    LightningBolt = 13836, // Thunderhead->self, 4.7s cast, range 8 circle
    Flamespitter = 13840, // Boss->self, 3.7s cast, range 6+R 120-degree cone
    TailSwipe = 13841, // Boss->self, 2.2s cast, range 12+R 90-degree cone
    MoldyGale = 13842, // Boss->self, 2.7s cast, range 40+R width 5 rect
    Levinspitter = 13843 // Boss->player, 7.7s cast, range 6 circle on that player
}

sealed class LightningBolt(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LightningBolt, 8f);
sealed class Flamespitter(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Flamespitter, new AOEShapeCone(10f, 60f.Degrees()));
sealed class TailSwipe(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TailSwipe, new AOEShapeCone(16f, 45f.Degrees()));
sealed class MoldyGale(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MoldyGale, new AOEShapeRect(44f, 2.5f));
sealed class Levinspitter(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.Levinspitter, 6f);

sealed class AetolusStates : StateMachineBuilder
{
    public AetolusStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<LightningBolt>()
            .ActivateOnEnter<Flamespitter>()
            .ActivateOnEnter<TailSwipe>()
            .ActivateOnEnter<MoldyGale>()
            .ActivateOnEnter<Levinspitter>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7754u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Aetolus(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Thunderhead));
    }
}
