// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Trial.T06Arkveld;

sealed class WyvernsVengeance(ModuleBase module) : Components.Exaflare(module, 6f)
{
    private readonly List<ulong> _casters = [];

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.WyvernsVengeance)
        {
            // advance doesn't matter for caster-matched tracking; use default WDir
            Lines.Add(new(
                caster.Position,
                default,
                Module.CastFinishAt(spell),
                timeToMove: 1.6d,
                explosionsLeft: 2,
                maxShownExplosions: 1
            ));
            _casters.Add(caster.InstanceID);
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.WyvernsVengeance1)
        {
            var idx = _casters.IndexOf(caster.InstanceID);
            if (idx < 0)
                return; // not one of our tracked helpers

            var line = Lines[idx];
            var loc = spell.TargetXZ;

            AdvanceLine(line, loc);

            if (line.ExplosionsLeft == 0)
            {
                Lines.RemoveAt(idx);
                _casters.RemoveAt(idx);
            }
        }
    }
}

// Not covered: the laser's predicted path.

sealed class WyvernsWealAOE(ModuleBase module)
    : Components.SimpleAOEGroups(module, [(uint)AID.WyvernsWeal1, (uint)AID.WyvernsWeal4], new AOEShapeRect(60f, 3f));

sealed class WyvernsWealPulses(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeRect _shape = new(60f, 3f);
    private readonly List<AOEInstance> _aoes = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => _aoes.AsSpan();

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.WyvernsWeal2)
            _aoes.Add(new AOEInstance(_shape, caster.Position, caster.Rotation, World.FutureTime(0.8f)));
    }

    public override void Update()
    {
        var now = World.CurrentTime;
        _aoes.RemoveAll(a => a.Activation <= now);
    }
}

// Wyvern's Weal: the whole side of the boss its sweep cast hits is forbidden.
sealed class WyvernsWealIrregularCastLane(ModuleBase module) : Components.GenericAOEs(module)
{
    private const float LenFront = 60f;
    private const float LenBack = 20f;
    private const float Narrow = 1f;
    private const float Wide = 60f;

    private AOEShapeRect? _shape;
    private SDRect? _forbid;
    private WPos _origin;
    private Angle _rotation;
    private DateTime _until;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (_shape == null || World.CurrentTime >= _until)
            return default;

        return new AOEInstance[] { new(_shape, _origin, _rotation, _until) };
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (caster != Module.PrimaryActor)
            return;

        if (spell.Action.ID is not 45046u and not 45047u)
            return;

        // 45047 sweeps the right side, 45046 the left
        var dangerOnRight = spell.Action.ID == 45047u;

        _rotation = spell.Rotation;
        var forward = _rotation.ToDirection();
        var left = new WDir(-forward.Z, forward.X);

        var lw = dangerOnRight ? Narrow : Wide;
        var rw = dangerOnRight ? Wide : Narrow;
        var halfW = (lw + rw) * 0.5f;
        var lateralShift = (lw - rw) * 0.5f;

        // origin shifted sideways so the narrow side is safe
        _origin = caster.Position + lateralShift * left;

        // pull the lane backward so it covers behind boss
        _origin -= forward * LenBack;

        _shape = new AOEShapeRect(LenFront, halfW, LenBack);
        _forbid = new SDRect(_origin, forward, LenFront, LenBack, halfW);

        _until = Module.CastFinishAt(spell); // ~7s cast
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (caster == Module.PrimaryActor && (spell.Action.ID == 45046u || spell.Action.ID == 45047u))
        {
            _shape = null;
            _forbid = null;
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_forbid == null || World.CurrentTime >= _until)
            return;

        hints.AddForbiddenZone(_forbid, _until);
    }
}
