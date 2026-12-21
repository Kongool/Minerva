// Eureka Pyros, Askalaphos (NM). Hand-written from two pulls; BossmodReborn has no Pyros fights.
// Soporific comes with two pulls that have no cast bar; the second drags everyone onto its middle 2.0s before it lands,
// so the circle is drawn only after that pull. A toon still cannot run out in time: that needs Arm's Length or
// Surecast, which nothing tells the rotation to press.
// Gravity and Water III land on the player they are cast on: a circle on that player to keep out of.
using System;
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
    PullOntoIt = 13326, // Helper->self, no cast, drags everyone onto its middle; 4s after PullNear
    PullNear = 13327, // Helper->self, no cast, drags everyone to a yalm or two from it
    Soporific = 13328, // Boss->self, 4.7s cast, range 6 circle
    OnThePropertiesOfGravity = 13330, // Boss->player, 4.2s cast, range 6 circle on that player
    Ruffle = 13333, // WindFamiliar->self, 3.2s cast, range 40+R width 5 rect
    CheckOut = 13334, // Boss->self, 2.7s cast, single-target
    Earthstorm = 13335, // EarthFamiliar->self, 2.7s cast, range 14+R width 8 rect
    WaterIII = 13339, // WaterFamiliar->player, 2.7s cast, range 8 circle on that player
    OnThePropertiesOfDarkness = 13340, // Boss->player, 2.7s cast, single-target
    OnThePropertiesOfDarknessAll = 13341 // Boss->self, 2.7s cast, raidwide
}

sealed class Soporific(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.Soporific)
{
    private const double Dragged = 0.5d; // from the pull's hit to the toon being dragged
    private const double WithoutPull = 1.5d; // of the cast left: drawn by then whether the pull came or not

    private static readonly AOEShapeCircle Shape = new(6f);
    private AOEInstance[] aoe = [];
    private DateTime pulled;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (aoe.Length == 0)
            return [];
        var now = World.CurrentTime;
        var shown = pulled != default ? now >= pulled.AddSeconds(Dragged) : (aoe[0].Activation - now).TotalSeconds <= WithoutPull;
        return shown ? aoe : [];
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Soporific)
        {
            aoe = [new(Shape, caster.Position, default, Module.CastFinishAt(spell))];
            pulled = default;
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Soporific)
            aoe = [];
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.PullOntoIt && aoe.Length != 0)
            pulled = World.CurrentTime;
    }
}

sealed class OnThePropertiesOfDarknessAll(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.OnThePropertiesOfDarknessAll);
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
            .ActivateOnEnter<WaterIII>()
            .ActivateOnEnter<OnThePropertiesOfDarknessAll>();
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
