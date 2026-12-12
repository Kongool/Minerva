// Eureka Pyros, Askalaphos (NM, R2.6). Written from one pull of 78s, 2026-12-10 20:41; BossmodReborn has no Pyros fights.
//  - Soporific: a circle of 6 on it, 16,325 at most; all eight of ours were in it (0.9y to 5.7y).
//  - On the Properties of Gravity and the Water Familiar's Water III land on the player they are cast on (Gravity hit at
//    7.8y from where its cast began and missed nearer), so each is a circle on that player to keep out of.
//  - Not drawn: two hits from a helper with no cast bar, 4s apart and twice in the pull, that reach everyone for no
//    damage (a pull and a push, by the look of it; the second pair brackets Soporific).
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Askalaphos;

public enum OID : uint
{
    Boss = 0x248A, // R2.6
    Helper = 0x2562, // R0.5
    EarthFamiliar = 0x255F, // R2.2
    WaterFamiliar = 0x2560, // R2.4
    WindFamiliar = 0x2568 // R1.0
}

public enum AID : uint
{
    AutoAttack = 13427, // Boss->player, no cast, single-target
    Unknown1 = 13326, // Helper->self, no cast, hits everyone for no damage
    Unknown2 = 13327, // Helper->self, no cast, hits everyone for no damage
    Soporific = 13328, // Boss->self, 4.7s cast, range 6 circle
    OnThePropertiesOfGravity = 13330, // Boss->player, 4.2s cast, range 6 circle on that player
    Ruffle = 13333, // WindFamiliar->self, 3.2s cast, range 40+R width 5 rect
    CheckOut = 13334, // Boss->self, 2.7s cast, single-target
    Earthstorm = 13335, // EarthFamiliar->self, 2.7s cast, range 14+R width 8 rect
    WaterIII = 13339, // WaterFamiliar->player, 2.7s cast, range 8 circle on that player
    OnThePropertiesOfDarkness = 13340 // Boss->player, 2.7s cast, single-target
}

sealed class Soporific(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Soporific, 6f);
sealed class OnThePropertiesOfGravity(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.OnThePropertiesOfGravity, 6f);
sealed class Ruffle(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Ruffle, new AOEShapeRect(41f, 2.5f));
sealed class Earthstorm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Earthstorm, new AOEShapeRect(16.2f, 4f));
sealed class WaterIII(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.WaterIII, 8f);

sealed class AskalaphosStates : StateMachineBuilder
{
    public AskalaphosStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Soporific>()
            .ActivateOnEnter<OnThePropertiesOfGravity>()
            .ActivateOnEnter<Ruffle>()
            .ActivateOnEnter<Earthstorm>()
            .ActivateOnEnter<WaterIII>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7742u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Askalaphos(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.EarthFamiliar));
        Arena.Actors(Enemies((uint)OID.WaterFamiliar));
        Arena.Actors(Enemies((uint)OID.WindFamiliar));
    }
}
