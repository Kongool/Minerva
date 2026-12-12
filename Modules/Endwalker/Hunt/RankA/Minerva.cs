// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Endwalker.Hunt.RankA.Minerva;

public enum OID : uint
{
    Boss = 0x3609 // R6.000, x1
}

public enum AID : uint
{
    AutoAttack = 872,

    AntiPersonnelBuild = 27297, // Boss->self, 5.0s cast, single-target, visual
    RingBuild = 27298, // Boss->self, 5.0s cast, single-target, visual
    BallisticMissileCircle = 27299, // Boss->location, 3.5s cast, range 6 circle
    BallisticMissileDonut = 27300, // Boss->location, 3.5s cast, range 6-20 donut
    Hyperflame = 27301, // Boss->self, 5.0s cast, range 60 60-degree cone
    SonicAmplifier = 27302, // TODO: never seen one...
    HammerKnuckles = 27304, // Boss->player, 5.0s cast, single-target
    BallisticMissileMarkTarget = 27377, // Boss->player, no cast, single-target
    BallisticMissileCircleWarning = 27517, // Boss->player, 6.5s cast, single-target
    BallisticMissileDonutWarning = 27518 // Boss->player, 6.5s cast, single-target
}

class BallisticMissile(ModuleBase module) : Components.GenericAOEs(module)
{
    private AOEShape? _activeMissile;
    private Actor? _activeTarget;
    private WPos _activeLocation;
    private static readonly AOEShapeCircle circle = new(6f);
    private static readonly AOEShapeDonut donut = new(6f, 20f);

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (_activeMissile != null)
            return new AOEInstance[1] { new(_activeMissile, _activeTarget?.Position ?? _activeLocation) };
        return [];
    }

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (!(Module.PrimaryActor.CastInfo?.IsSpell() ?? false))
            return;

        var hint = Module.PrimaryActor.CastInfo.Action.ID switch
        {
            (uint)AID.AntiPersonnelBuild or (uint)AID.RingBuild => "Select next AOE type",
            (uint)AID.BallisticMissileCircleWarning or (uint)AID.BallisticMissileDonutWarning => "Select next AOE target",
            _ => "",
        };
        if (hint.Length > 0)
            hints.Add(hint);
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.BallisticMissileCircleWarning:
                _activeMissile = circle;
                _activeTarget = World.Actors.Find(spell.TargetID);
                break;
            case (uint)AID.BallisticMissileDonutWarning:
                _activeMissile = donut;
                _activeTarget = World.Actors.Find(spell.TargetID);
                break;
            case (uint)AID.BallisticMissileCircle:
            case (uint)AID.BallisticMissileDonut:
                _activeLocation = spell.LocXZ;
                break;
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.BallisticMissileCircleWarning:
            case (uint)AID.BallisticMissileDonutWarning:
                _activeLocation = _activeTarget?.Position ?? default;
                _activeTarget = null;
                break;
            case (uint)AID.BallisticMissileCircle:
            case (uint)AID.BallisticMissileDonut:
                _activeMissile = null;
                break;
        }
    }
}

class Hyperflame(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Hyperflame, new AOEShapeCone(60f, 30f.Degrees()));
class SonicAmplifier(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.SonicAmplifier);
class HammerKnuckles(ModuleBase module) : Components.SingleTargetCast(module, (uint)AID.HammerKnuckles);

class MinervaStates : StateMachineBuilder
{
    public MinervaStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BallisticMissile>()
            .ActivateOnEnter<Hyperflame>()
            .ActivateOnEnter<SonicAmplifier>()
            .ActivateOnEnter<HammerKnuckles>();
    }
}

[ModuleInfo(Group = ModuleGroup.Hunt, CFCID = 0u, NameID = 10627u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "ported from BossmodReborn")]
public class Minerva(WorldState ws, Actor primary) : SimpleBossModule(ws, primary);
