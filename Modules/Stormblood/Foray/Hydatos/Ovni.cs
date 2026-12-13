// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Ovni;

public enum OID : uint
{
    Boss = 0x2685, // R16.0
    UnfoundOgre = 0x26BF, // R1.3
}

public enum AID : uint
{
    AutoAttack1 = 14781, // Boss->player, no cast, single-target
    AutoAttack2 = 15228, // UnfoundOgre->player, no cast, single-target

    RockHard = 14786, // Boss->location, 3.0s cast, range 8 circle
    TorrentialTorment = 14785, // Boss->self, 5.0s cast, range 40+R 45-degree cone
    Fluorescence = 14789, // Boss->self, 3.0s cast, single-target
    PullOfTheVoid = 14782, // Boss->self, 3.0s cast, range 30 circle
    Megastorm = 14784, // Boss->self, 5.0s cast, range ?-40 donut
    IonShower = 14787, // Boss->player, 5.0s cast, single-target
    IonStorm = 14788, // Boss->players, no cast, range 20 circle
    VitriolicBarrage = 14790, // Boss->self, 4.0s cast, range 25+R circle
    ConcussiveOscillation = 14783, // Boss->self, 5.0s cast, range 24 circle
    StraightPunch = 15430, // UnfoundOgre->player, no cast, single-target
    PlainPound = 15431 // UnfoundOgre->self, 3.0s cast, range 6 circle
}

public enum IconID : uint
{
    IonShower = 111 // player->self
}

public enum SID : uint
{
    DamageUp = 1766 // Boss->Boss, extra=0x1
}

class PullOfTheVoid(ModuleBase module) : Components.SimpleKnockbacks(module, (uint)AID.PullOfTheVoid, 30f, shape: new AOEShapeCircle(30f), kind: Kind.TowardsOrigin, minDistanceBetweenHitboxes: true);
class Megastorm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Megastorm, new AOEShapeDonut(5f, 40f));
class ConcussiveOscillation(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ConcussiveOscillation, 24f);
class VitriolicBarrage(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.VitriolicBarrage);
// BossmodReborn calls it a raidwide, and for a player at level it is one (400 to 10,000 on twelve strangers,
// 2026-12-12). On our toons it was 28,000 to 32,000 of 31,000 to 34,000, twice, and the second killed two. The sheet
// gives it 25y past Ovni's edge, 41y from its middle, so a toon that can be out of that by the end of the cast is
// sent out: one standing 19.3y or more from the middle when the cast starts (the casters; the two that died stood at
// 20y to 22y). A toon in melee cannot make it on foot (simulated: hit all the same, and 10 points of uptime gone), so
// for it nothing is drawn and it keeps hitting. NOT seen to miss anyone yet: everyone recorded was inside 41y.
// A second pull (16:40) says the same: sixteen hits on ours, 10.7y to 37.6y out, none outside 41y.
// Barrage is announced, though nothing here uses it yet: in both pulls each of the four came 7s after the start of a
// Torrential Torment that itself began 4s to 5s after a Rock Hard, and no other Torment was followed by one. A melee
// toon leaving when that Torment lands would have 6s to get out; it costs about ten seconds on Ovni each time.
// Under Fluorescence's Damage Up it is no raidwide at all. 2026-12-12 22:39: nobody dispelled the buff for 37s, a
// Barrage came under it and took 87,000 to 101,000 off every toon inside 41y -- six dead; Korha lived on 3,500 of
// 47,287 and the bard, already sent out, was not touched. The same cast without the buff 80s later did 15,000. So
// while Ovni has Damage Up, everyone but a tank is sent out, and early, on the tell above: in seven of eight Barrages
// over four pulls the cast began 6.7s to 7.2s after a Torrential Torment that began 4.1s to 4.6s after a Rock Hard
// (the eighth came 4.1s after a Rock Hard that followed a Torment). A tank stays: it holds Ovni and it lived.
class VitriolicBarrageReach(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.VitriolicBarrage)
{
    private const float Reach = 41f;
    private const float RunSpeed = 6f;
    private const double PairWithin = 8d;        // Rock Hard and Torment begin this close together before a Barrage
    private const double LandsAfterTorment = 10.5d; // cast 7.1s after the Torment begins, 3.9s long; half a second early
    private const double LandsAfterRockHard = 7.5d; // the other order: cast 4.1s after the Rock Hard begins

    private bool damageUp;
    private DateTime rockHardAt, tormentAt, expectedAt;

    private static readonly AOEShapeCircle Shape = new(Reach);
    private readonly Dictionary<int, bool> leaves = [];
    private AOEInstance[] aoe = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (damageUp && actor.Class.GetClassCategory() != ClassCategory.Tank)
        {
            if (aoe.Length != 0)
                return aoe;
            // announced, not cast yet; given up two seconds after it should have landed
            if (expectedAt != default && World.CurrentTime < expectedAt.AddSeconds(2d))
                return new AOEInstance[] { new(Shape, Module.PrimaryActor.Position, default, expectedAt) };
        }
        if (aoe.Length == 0)
            return [];
        if (!leaves.TryGetValue(slot, out var can))
        {
            // decided once, where the toon stands when it first sees the cast: half way out is no time to turn back
            var left = (float)(aoe[0].Activation - World.CurrentTime).TotalSeconds;
            can = Reach + 0.5f - (actor.Position - aoe[0].Origin).Length() <= RunSpeed * left;
            leaves[slot] = can;
        }
        return can ? aoe : [];
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        var now = World.CurrentTime;
        switch (spell.Action.ID)
        {
            case (uint)AID.VitriolicBarrage:
                aoe = [new(Shape, caster.Position, default, Module.CastFinishAt(spell))];
                leaves.Clear();
                expectedAt = default;
                break;
            case (uint)AID.TorrentialTorment:
                tormentAt = now;
                if ((now - rockHardAt).TotalSeconds <= PairWithin)
                    expectedAt = now.AddSeconds(LandsAfterTorment);
                break;
            case (uint)AID.RockHard:
                rockHardAt = now;
                if ((now - tormentAt).TotalSeconds <= PairWithin)
                    expectedAt = now.AddSeconds(LandsAfterRockHard);
                break;
            default:
                // whatever else Ovni casts next took the pair's place (Fluorescence did, three times)
                if (caster == Module.PrimaryActor)
                    expectedAt = default;
                break;
        }
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (actor == Module.PrimaryActor && status.ID == (uint)SID.DamageUp)
            damageUp = true;
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (actor == Module.PrimaryActor && status.ID == (uint)SID.DamageUp)
            damageUp = false;
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.VitriolicBarrage)
            aoe = [];
    }
}
class RockHard(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RockHard, 8);
class TorrentialTorment(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TorrentialTorment, new AOEShapeCone(56f, 22.5f.Degrees()));
class Fluorescence(ModuleBase module) : Components.Dispel(module, (uint)SID.DamageUp);
class IonShower(ModuleBase module) : Components.GenericStackSpread(module, raidwideOnResolve: false)
{
    private int _numCasts;

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.IonShower && World.Actors.Find(targetID) is { } target)
        {
            _numCasts = 0;
            Spreads.Add(new(target, 20f, World.FutureTime(5d)));
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.IonStorm && ++_numCasts >= 3)
            Spreads.Clear();
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var found = false;
        var count = Spreads.Count;
        var spreads = CollectionsMarshal.AsSpan(Spreads);
        for (var i = 0; i < count; ++i)
        {
            if (spreads[i].Target == actor)
            {
                found = true;
                break;
            }
        }
        if (found) // just gtfo from boss as far as possible
        {
            var pos = Module.PrimaryActor.Position;
            hints.GoalZones.Add(p => (p - pos).LengthSq() > 1600f ? 100f : default);
        }
        else
        {
            base.AddAIHints(slot, actor, assignment, hints);
        }
    }
}

class PlainPound(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.PlainPound, 6);

class OvniStates : StateMachineBuilder
{
    public OvniStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<PullOfTheVoid>()
            .ActivateOnEnter<Megastorm>()
            .ActivateOnEnter<ConcussiveOscillation>()
            .ActivateOnEnter<VitriolicBarrage>()
            .ActivateOnEnter<VitriolicBarrageReach>()
            .ActivateOnEnter<RockHard>()
            .ActivateOnEnter<TorrentialTorment>()
            .ActivateOnEnter<IonShower>()
            .ActivateOnEnter<Fluorescence>()
            .ActivateOnEnter<PlainPound>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8060u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "xan, Malediktus (ported from BMR)")]
public class Ovni(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
{
    // fought among Hydatos's own mobs, and BossmodReborn's list of what it does has holes (Daphne's far Tentacles):
    // the cast-bar guess goes on drawing every cast the AID enum above does not name
    protected override bool GuessCoversOthers => true;

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.UnfoundOgre));
    }

    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            e.Priority = e.Actor.OID switch
            {
                (uint)OID.Boss => 1,
                _ when e.Actor.InCombat => 0,
                _ => AIHints.Enemy.PriorityUndesirable
            };
        }
    }
}
