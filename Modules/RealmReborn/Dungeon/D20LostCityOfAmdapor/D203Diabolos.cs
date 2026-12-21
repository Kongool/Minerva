// Lost City of Amdapor, Diabolos. Hand-written from one pull; BossmodReborn has no module for this dungeon.
// The shapes are measured from who was hit, not read off the sheet.
// Not covered: Ruinous Omen's doors (a matching pair of the eight gates must be opened; which pair is unknown),
// Camisado, Noctoshield.
using System;
using System.Collections.Generic;
using Minerva;

namespace Minerva.RealmReborn.Dungeon.D20LostCityOfAmdapor.D203Diabolos;

public enum OID : uint
{
    Diabolos = 0xA7C, // R1.5
    GravityOrb = 0xA8B, // R1.5, left where Graviball lands, for the rest of the fight
    DiabolicGate = 0xB84 // two of them at (0, -22.1)
}

public enum AID : uint
{
    AutoAttack = 1882, // Diabolos->tank, no cast, a 90-degree cone in front: it hit at 0-41 degrees off and 8.8y, missed at 56
    Camisado = 1883, // Diabolos->tank, no cast, single-target
    Nightmare = 1884, // Diabolos->self, 3.7s cast, sleeps everyone whichever way they face
    Graviball = 1890, // Diabolos->player, 1.7s cast, single-target; a Gravity Orb appears where the player stands at the end
    CriticalGravity = 1891, // Gravity Orb->self, no cast: hit at up to 6.0y, missed at 8.7y
    Noctoshield = 1892, // Diabolos->self
    RuinousOmen = 1893, // Diabolos->self, 14.7s cast, raidwide; the doors answer it
    UltimateTerror = 1894 // Diabolos->self, 3.7s cast, donut: clear at 7.1-8.2y, hit at 10.4y and at 21.0y
}

sealed class AutoAttack(ModuleBase module) : Components.Cleave(module, (uint)AID.AutoAttack, new AOEShapeCone(10.5f, 45f.Degrees()));
sealed class UltimateTerror(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.UltimateTerror, new AOEShapeDonut(8f, 30f));
sealed class Nightmare(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.Nightmare, "Sleep on everyone");
sealed class RuinousOmen(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.RuinousOmen, "Open a matching pair of doors");

/// <summary>
/// The orb stays for good where the marked player stands when the cast ends, so it is carried clear of Ultimate
/// Terror's safe hole round the boss. A danger zone, not an assigned spot, so that the run starts at once.
/// </summary>
sealed class Graviball(ModuleBase module) : ModuleComponent(module)
{
    /// <summary>Ultimate Terror's hole plus the orb's own reach.</summary>
    private const float ClearOfTheHole = 16f;

    private Actor? target;
    private DateTime lands;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == (uint)AID.Graviball)
        {
            target = World.Actors.Find(cast.TargetID);
            lands = Module.CastFinishAt(cast);
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == (uint)AID.Graviball)
        {
            target = null;
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (actor == target)
        {
            hints.AddForbiddenZone(new SDCircle(Module.PrimaryActor.Position, ClearOfTheHole), lands);
        }
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (actor == target)
        {
            hints.Add("Carry the orb to the wall!");
        }
    }
}

/// <summary>
/// Each orb pulses with no cast bar: about 5s after appearing, then every 15.0-15.3s. Both are taken a little short.
/// </summary>
sealed class CriticalGravity(ModuleBase module) : Components.GenericAOEs(module)
{
    private const double FirstPulse = 4.8d;
    private const double BetweenPulses = 15d;

    private static readonly AOEShapeCircle circle = new(8f);
    // an orb that was already there when the module started is not in here, and counts as due now
    private readonly Dictionary<ulong, DateTime> nextPulse = [];
    private AOEInstance[] _aoes = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => _aoes;

    public override void Update()
    {
        var orbs = Module.Enemies((uint)OID.GravityOrb);
        var count = 0;
        for (var i = 0; i < orbs.Count; ++i)
        {
            if (!orbs[i].IsDeadOrDestroyed)
            {
                ++count;
            }
        }
        if (_aoes.Length != count)
        {
            _aoes = new AOEInstance[count];
        }
        var index = 0;
        for (var i = 0; i < orbs.Count; ++i)
        {
            var orb = orbs[i];
            if (!orb.IsDeadOrDestroyed)
            {
                _aoes[index++] = new(circle, orb.Position, default, nextPulse.GetValueOrDefault(orb.InstanceID));
            }
        }
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.GravityOrb)
        {
            nextPulse[actor.InstanceID] = World.FutureTime(FirstPulse);
        }
    }

    public override void OnActorDestroyed(Actor actor)
    {
        nextPulse.Remove(actor.InstanceID);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.CriticalGravity)
        {
            nextPulse[caster.InstanceID] = World.FutureTime(BetweenPulses);
        }
    }
}

sealed class D203DiabolosStates : StateMachineBuilder
{
    public D203DiabolosStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<AutoAttack>()
            .ActivateOnEnter<UltimateTerror>()
            .ActivateOnEnter<Nightmare>()
            .ActivateOnEnter<RuinousOmen>()
            .ActivateOnEnter<Graviball>()
            .ActivateOnEnter<CriticalGravity>();
    }
}

[ModuleInfo(Group = ModuleGroup.CFC, GroupID = 22u, CFCID = 22u, NameID = 2564u, PrimaryActorOID = (uint)OID.Diabolos, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva (from recordings)")]
// the eight doors stand on a ring 22.1y from the middle of the room, which is the wall
public sealed class D203Diabolos(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(22f));
