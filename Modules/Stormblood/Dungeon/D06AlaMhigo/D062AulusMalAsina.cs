// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Dungeon.D06AlaMhigo.D062AulusMalAsina;

public enum OID : uint
{
    Boss = 0x1BA6, // R2.1
    PrototypeBit1 = 0x1BA7, // R0.6
    PrototypeBit2 = 0x1BA8, // R0.6
    EmptyVessel = 0x1BAF, // R0.5
    OutOfBodyPhase = 0x1DD8, // R3.0
    Helper = 0x18D6
}

public enum AID : uint
{
    AutoAttack = 9304, // Boss->player, no cast, single-target

    ManaBurst = 8271, // Boss->self, 3.0s cast, range 40 circle

    OrderToCharge = 8279, // Boss->self, 3.0s cast, single-target
    PrototypeBitVisual = 8275, // PrototypeBit1/PrototypeBit2->location, no cast, ???
    OrderToFire = 8280, // Boss->self, 3.0s cast, single-target
    AetherochemicalGrenado = 8282, // PrototypeBit1->location, 3.5s cast, range 8 circle
    IntegratedAetheromodulator = 8283, // PrototypeBit1->self, 3.0s cast, range 12-15 donut, -R inner and +R outer

    MagitekDisruptor = 8272, // Boss->self, 3.0s cast, range 40 circle, stuns raid
    MindjackPull = 8274, // Helper->player, no cast, single-target, pull 30, between centers
    MindjackVisual1 = 8273, // Helper->self, no cast, single-target
    MindjackVisual2 = 8270, // Boss->self, 3.0s cast, ???
    ReturnToBodyVisual = 8278, // Helper->EmptyVessel, no cast, single-target
    MagitekRay = 8276, // PrototypeBit2->self, 3.0s cast, range 45+R width 2 rect

    DemimagicksVisual = 8285, // Boss->self, 5.0s cast, single-target
    Demimagicks = 8286, // Helper->player, 5.0s cast, range 5 circle, spread
}

public enum TetherID : uint
{
    MindJack = 45 // EmptyVessel->player
}

class AetherochemicalGrenado(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.AetherochemicalGrenado, 8f);
class IntegratedAetheromodulator(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.IntegratedAetheromodulator, new AOEShapeDonut(11.4f, 15.6f));
class MagitekRay(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MagitekRay, new AOEShapeRect(45.6f, 1f));
class ManaBurst(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.ManaBurst);
class Demimagicks(ModuleBase module) : Components.SpreadFromCastTargets(module, (uint)AID.Demimagicks, 5f);
class MindJack(ModuleBase module) : ModuleComponent(module)
{
    // the Empty Vessel each jacked player has to walk back to and interact with
    private readonly List<(Actor vessel, ulong target)> _tethers = [];

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        if (tether.ID == (uint)TetherID.MindJack)
            _tethers.Add(new(source, tether.Target));
    }

    public override void OnUntethered(Actor source, in ActorTetherInfo tether)
    {
        if (tether.ID == (uint)TetherID.MindJack)
        {
            var count = _tethers.Count;
            var id = tether.Target;
            for (var i = 0; i < count; ++i)
            {
                var t = _tethers[i];
                if (t.target == id)
                {
                    // this player's entry: BossmodReborn removes [0], which may be another player's
                    _tethers.RemoveAt(i);
                    return;
                }
            }
        }
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        for (var i = 0; i < _tethers.Count; ++i)
            if (_tethers[i].target == actor.InstanceID)
            {
                hints.Add("Walk back to your body and interact with it!");
                return;
            }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var count = _tethers.Count;
        if (count == 0)
            return;
        var id = actor.InstanceID;
        for (var i = 0; i < count; ++i)
        {
            var t = _tethers[i];
            if (t.target == id)
            {
                // At MaxValue it is somewhere to go, not a hit: as live danger (BossmodReborn's way) a Magitek Ray across the
                // body leaves no safe cell.
                hints.AddForbiddenZone(new SDInvertedCircle(t.vessel.Position, 2f), DateTime.MaxValue);
                // The body must also be interacted with; Minerva presses nothing, so this is for whatever does.
                hints.InteractWithTarget = t.vessel;
                return;
            }
        }
    }
}

class D062AulusMalAsinaStates : StateMachineBuilder
{
    public D062AulusMalAsinaStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<AetherochemicalGrenado>()
            .ActivateOnEnter<IntegratedAetheromodulator>()
            .ActivateOnEnter<ManaBurst>()
            .ActivateOnEnter<MindJack>()
            .ActivateOnEnter<MagitekRay>()
            .ActivateOnEnter<Demimagicks>();
    }
}

[ModuleInfo(CFCID = 247u, NameID = 6038u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "The Combat Reborn Team (Malediktus) (ported from BMR)")]
public class D062AulusMalAsina(WorldState ws, Actor primary) : ModuleBase(ws, primary, arena.Center, arena)
{
    private static readonly ArenaBoundsCustom arena = new([new Circle(new(250, -70), 19.75f)], [new Rectangle(new(250, -50), 20, 1.25f), new Rectangle(new(250, -90), 20, 1.25f)]);
}
