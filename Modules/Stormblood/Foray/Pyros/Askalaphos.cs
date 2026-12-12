// Eureka Pyros, Askalaphos (NM, R2.6). Written from two pulls, 2026-12-10 20:41 (78s) and 2026-12-12 14:23 (115s, the
// first under this module); BossmodReborn has no Pyros fights.
//  - Soporific (4.7s, a circle of 6 on it, Sleep) comes with two pulls from a helper that have no cast bar and reach
//    everyone: the first (13327) 1.1s before the cast starts, to a yalm or two from it; the second (13326) 3.0s into
//    the cast, onto its very middle, 2.0s before Soporific lands. The toon is let go half a second after a pull hits
//    and is dragged at about 30y a second. Both days every toon walked out to 7.4y at the cast, was dragged back the
//    whole way (at the middle 0.9s after the hit), and had a second left: hit at 0.9y to 5.7y, sixteen toons out of
//    sixteen, every recorded one asleep. Walking out at the cast is wasted: so the circle is not drawn until the
//    second pull has dragged the toon (half a second after it hits). The toon keeps hitting for those three seconds
//    and is dragged from melee instead of from 7.4y.
//    THIS DOES NOT GET IT OUT. Simulated with the pull (dodgesim KB_PULL, toons running 4.5y a second as they did),
//    it ends a third of a yalm further out than before and is still hit; what it buys is 3% of uptime. On foot the
//    second after the drag is not enough (toons ran out at 4.2 to 6.1y a second). What would settle it is Arm's
//    Length or Surecast before the second pull, which is the rotation's to press and which nothing tells it to.
//    If the second pull has not come with 1.5s of the cast left, the circle is drawn anyway.
//  - The pair of pulls also comes with Check Out (2.7s), after which nothing lands.
//  - On the Properties of Gravity and the Water Familiar's Water III land on the player they are cast on (Gravity hit at
//    7.8y from where its cast began and missed nearer), so each is a circle on that player to keep out of.
//  - On the Properties of Darkness comes two ways: 13340 on one player, 13341 on everyone (1,300 to 4,200 on 12-12).
//  - The Overdue Tomes around it are the field's; the cast-bar guess draws their Gravity, and did under this module.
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
