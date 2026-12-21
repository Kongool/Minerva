// Eureka Pyros, Eldthurs (NM). Hand-written from one pull; BossmodReborn has no Pyros fights.
// Shapes are the sheet's; nothing but Fiery Sneeze, which reaches everyone, was seen to hit. Mash was not seen at all.
// Syrup is the Pyros Slimes', the trash it stands among.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Eldthurs;

public enum OID : uint
{
    Boss = 0x2484, // R2.85
    Helper = 0x2559, // R0.5
    SulphuricSlime = 0x255A, // R1.5
    PyrosSlime = 0x24F8 // R1.5, field trash
}

public enum AID : uint
{
    AutoAttack = 13301, // Boss->player, no cast, single-target

    Scoop = 13302, // Boss->self, 3.7s cast, range 15+R 120-degree cone
    Spin = 13303, // Boss->self, 3.7s cast, range 11 circle
    Buffet = 13304, // Boss->self, 3.7s cast, range 8+R 120-degree cone
    Mash = 13305, // Boss->self, range 12+R width 4 rect (sheet; not seen)
    FierySneezeVisual = 13306, // Boss->self, 3.7s cast, single-target
    FierySneeze = 13307, // Helper->self, no cast, range 50 circle
    Detonation = 13308, // SulphuricSlime->self, 1.7s cast, range 6 circle
    SpinSlimes = 13313, // Helper->self, no cast, hits the Sulphuric Slimes only

    Syrup = 13919 // PyrosSlime->location, 2.7s cast, range 4 circle
}

sealed class Scoop(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Scoop, new AOEShapeCone(17.85f, 60f.Degrees()));
sealed class Spin(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Spin, 11f);
sealed class Buffet(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Buffet, new AOEShapeCone(10.85f, 60f.Degrees()));
sealed class Mash(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Mash, new AOEShapeRect(14.85f, 2f));
sealed class FierySneeze(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.FierySneezeVisual);
sealed class Detonation(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Detonation, 6f);
sealed class Syrup(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Syrup, 4f);

sealed class EldthursStates : StateMachineBuilder
{
    public EldthursStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Scoop>()
            .ActivateOnEnter<Spin>()
            .ActivateOnEnter<Buffet>()
            .ActivateOnEnter<Mash>()
            .ActivateOnEnter<FierySneeze>()
            .ActivateOnEnter<Detonation>()
            .ActivateOnEnter<Syrup>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7727u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Eldthurs(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.SulphuricSlime));
        Arena.Actors(Enemies((uint)OID.PyrosSlime));
    }

    protected override bool Pointless(uint oid) => oid == (uint)OID.SulphuricSlime; // dies with its own Detonation
}
