// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.ProvenanceWatcher;

public enum OID : uint
{
    Boss = 0x2686, // R12.000, x1
    Helper1 = 0x2687, // R0.500, x1
    Charybdis = 0x2768, // R1.000, x0 (spawn during fight)
    Helper3 = 0x277B, // R0.500, x0 (spawn during fight)
    Helper4 = 0x277E, // R12.000, x0 (spawn during fight)
    Icicle = 0x2769, // R2.500, x0 (spawn during fight)
}

public enum AID : uint
{
    AutoAttack = 14983, // Boss->player, no cast, single-target
    TheScarletPrice = 15001, // Boss->player, 5.0s cast, range 3 circle
    TheScarletWhisper = 15000, // Boss->self, 4.0s cast, range 10+R 120-degree cone
    Reforge = 14987, // Boss->self, 5.0s cast, single-target
    EuhedralSwat = 14992, // Helper4->self, 6.0s cast, range 100 width 26 rect
    Touchdown = 14993, // Boss->self, no cast, range 50 circle
    PillarImpact = 15346, // Icicle->self, 2.5s cast, range 4+R circle
    PillarPierce = 15344, // Icicle->self, 4.0s cast, range 50+R width 10 rect
    Thunderstorm = 15005, // Helper3->location, 3.0s cast, range 5 circle
    IceAndLevin = 14997, // Boss->self, 5.0s cast, single-target
    Chillstorm = 15006, // Helper3->self, no cast, range 11-40 donut
    IceAndWind = 14996, // Boss->self, 5.0s cast, single-target
    Charybdis = 15002, // Helper2->location, no cast, range 6 circle
    HotTailFirst = 14999, // Boss->self, 5.0s cast, range 65+R width 16 rect
    HotTailSecond = 15007, // Boss->self, no cast, range 65+R width 16 rect
    AkhMornFirst = 14994, // Boss->players, 5.0s cast, range 6 circle
    AkhMornRest = 14995, // Boss->players, no cast, range 6 circle
    DiffractiveBreak = 14998 // Boss->self, 4.0s cast, range 40 circle
}

class TheScarletPrice(ModuleBase module) : Components.BaitAwayCast(module, (uint)AID.TheScarletPrice, 3f, true);
class TheScarletWhisper(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TheScarletWhisper, new AOEShapeCone(22f, 60f.Degrees()));
// Three bands through the middle of the floor, each 100 long from 50y out, so each stops 50y past the middle -- and the
// floor (the FATE's circle) is 51.5. That left a sliver past the far end of a band that the dodge took for the nearest
// safe ground: 2026-12-12 Saar and Grakur ran 12y down the band for it, met something solid 3y short and died on the
// band's centre line (176,000 each). Drawn 10y longer so a band runs off the floor and the way out is sideways.
class EuhedralSwat(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.EuhedralSwat, new AOEShapeRect(110f, 13f));
class Touchdown(ModuleBase module) : Components.RaidwideInstant(module, (uint)AID.Touchdown, 3.1d)
{
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        base.OnEventCast(caster, spell);

        if (Activation == default && spell.Action.ID == (uint)AID.EuhedralSwat)
            Activation = World.FutureTime(Delay);
    }
}
class PillarImpact(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.PillarImpact, 6.5f);
// 50 past its edge is 52.5; it hit Xia 53.0y down the line (41,050, dead), 2026-12-12. Drawn to 55.
class PillarPierce(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.PillarPierce, new AOEShapeRect(55f, 5));
class Thunderstorm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Thunderstorm, 5f);

class IceAndLevin(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.Chillstorm)
{
    private AOEInstance[] _aoe = [];
    private static readonly AOEShapeDonut donut = new(11f, 40f);

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => _aoe;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.IceAndLevin)
        {
            _aoe = [new(donut, spell.LocXZ, default, Module.CastFinishAt(spell, 1d))];
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            _aoe = [];
        }
    }
}
class Charybdis(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeCircle circle = new(6f);

    private readonly List<(ulong, WPos, DateTime, int)> casters = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        var count = casters.Count;
        if (count == 0)
            return [];
        var aoes = new AOEInstance[count];
        for (var i = 0; i < count; ++i)
        {
            var c = casters[i];
            aoes[i] = new(circle, c.Item2.Quantized(), default, c.Item3);
        }
        return aoes;
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.Charybdis)
            casters.Add((actor.InstanceID, actor.Position.Quantized(), World.FutureTime(4d), 19));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.Charybdis)
        {
            var id = caster.InstanceID;
            var aoes = CollectionsMarshal.AsSpan(casters);
            var len = aoes.Length;
            for (var i = 0; i < len; ++i)
            {
                ref var c = ref aoes[i];
                if (c.Item1 == id)
                {
                    if (--c.Item4 == 0)
                        casters.RemoveAt(i);
                    return;
                }
            }
        }
    }
}

class HotTail(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HotTailFirst, new AOEShapeRect(77f, 8f));

class HotTailSecond(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeRect rect = new(77f, 8f, 77f);
    private AOEInstance[] _aoe = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => _aoe;

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.HotTailFirst)
        {
            _aoe = [new(rect, caster.Position, spell.Rotation, World.FutureTime(3.1d))];
        }
        else if (spell.Action.ID == (uint)AID.HotTailSecond)
        {
            _aoe = [];
        }
    }
}

class AkhMorn(ModuleBase module) : Components.GenericStackSpread(module)
{
    private int castsLeft;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.AkhMornFirst)
        {
            // a target that is not loaded (a stranger, in a recording) left a stack with nobody in it, and every
            // later look at the stacks threw
            if (World.Actors.Find(spell.TargetID) is { } target)
            {
                Stacks.Add(new(target, 6f, activation: Module.CastFinishAt(spell)));
                castsLeft = 3;
            }
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.AkhMornRest && --castsLeft == 0)
            Stacks.Clear();
    }
}

class ProvenanceWatcherStates : StateMachineBuilder
{
    public ProvenanceWatcherStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<TheScarletPrice>()
            .ActivateOnEnter<TheScarletWhisper>()
            .ActivateOnEnter<EuhedralSwat>()
            .ActivateOnEnter<Touchdown>()
            .ActivateOnEnter<PillarImpact>()
            .ActivateOnEnter<PillarPierce>()
            .ActivateOnEnter<Thunderstorm>()
            .ActivateOnEnter<IceAndLevin>()
            .ActivateOnEnter<Charybdis>()
            .ActivateOnEnter<HotTail>()
            .ActivateOnEnter<HotTailSecond>()
            .ActivateOnEnter<AkhMorn>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 1423u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "xan (ported from BMR)")]
public class ProvenanceWatcher(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
{
    // fought among Hydatos's own mobs, and BossmodReborn's list of what it does has holes (Daphne's far Tentacles):
    // the cast-bar guess goes on drawing every cast the AID enum above does not name
    protected override bool GuessCoversOthers => true;
}
