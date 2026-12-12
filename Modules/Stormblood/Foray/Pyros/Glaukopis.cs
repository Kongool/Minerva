// Eureka Pyros, Glaukopis (NM, R3.2). Written from one pull of 139s, 2026-12-10 20:16; BossmodReborn has no Pyros fights.
//  - Each of its three attacks is followed by an Edict, on which its Daughters repeat it smaller.
//  - Shapes are the sheet's. Rush is cast at a spot and drawn as the line it runs there (the sheet gives a length of 3).
//  - Wilder Fire hit all 31 in reach, 12,159 at most.
//  - Not drawn: the Daughters' own Little Rush has a 0.2s cast, and they hit single players for 999,999 with no cast
//    bar five times in the pull, none of them ours; what earns that is not known.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Glaukopis;

public enum OID : uint
{
    Boss = 0x2485, // R3.2
    Daughter = 0x256B // R1.6
}

public enum AID : uint
{
    AutoAttack = 13420, // Boss->player, no cast, single-target
    BreakIII = 13412, // Boss->location, 3.7s cast, range 5 circle
    WilderFire = 13413, // Boss->self, 3.7s cast, raidwide
    BreakIIIEdict = 13414, // Boss->self, 2.7s cast; the Daughters cast Little Break III
    Tornado = 13415, // Boss->location, 3.7s cast, range 6 circle
    Rush = 13416, // Boss->location, 2.2s cast, width 5 charge
    LittleBreakIII = 13417, // Daughter->location, 2.7s cast, range 5 circle
    LittleTornado = 13419, // Daughter->location, 2.7s cast, range 6 circle
    RushEdict = 13436, // Boss->self, 2.7s cast; the Daughters rush
    TornadoEdict = 13437, // Boss->self, 2.7s cast; the Daughters cast Little Tornado
    LittleRush = 13457 // Daughter->location, 0.2s cast, single-target
}

sealed class BreakIII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BreakIII, 5f);
sealed class WilderFire(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.WilderFire);
sealed class Tornado(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Tornado, 6f);
sealed class Rush(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.Rush, 2.5f);
sealed class LittleBreakIII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LittleBreakIII, 5f);
sealed class LittleTornado(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LittleTornado, 6f);

sealed class GlaukopisStates : StateMachineBuilder
{
    public GlaukopisStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BreakIII>()
            .ActivateOnEnter<WilderFire>()
            .ActivateOnEnter<Tornado>()
            .ActivateOnEnter<Rush>()
            .ActivateOnEnter<LittleBreakIII>()
            .ActivateOnEnter<LittleTornado>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7729u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Glaukopis(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Daughter));
    }
}
