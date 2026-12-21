// Hand-written from a recording of the Aloalo Island variant dungeon (CFC 961). BossmodReborn's criterion Lala
// (C032Lala) is the same fight under other action ids, so its shapes and status table carry over.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Endwalker.Variant.V3AloaloIsland.V3Lala;

public enum OID : uint
{
    Boss = 0x4039,              // Lala
    Helper = 0x233C,            // also named Lala: casts the cleave, the pulses and the light
    Kapokapo = 0x403B,          // the flower the boss plants: one Rolling Spout each
    Rodiaki = 0x403C,           // the route add
    ArrowBright = 0x1EB941,     // marks a line of squares that fires first
    ArrowDim = 0x1EB942,        // marks a line that waits for the bright ones to finish
    Matsya = 0x3FE7,            // the NPC standing in, not part of the fight
}

public enum AID : uint
{
    AutoAttack = 872,
    ArcaneBlightFront = 34927,      // Lala->self: the wind-up, always facing 180 whichever way it cleaves
    ArcaneBlightLeft = 34928,       // a third wind-up, from the 21:08 pull
    ArcaneBlightBack = 34930,       // the other wind-up seen in the recording
    ArcaneBlightAOE = 34931,        // Helper->self: the cleave itself, and the only one that carries the angle
    Teleport = 34932,               // Lala->location, no cast
    ArcanePlot = 34933,             // Lala->self: creates the arrows
    ArcanePlot2 = 34934,            // the second form, same effect
    BrightPulseFirst = 34936,       // Helper->self, ~11.9s cast: the opening square of every line
    BrightPulseRest = 34937,        // Helper->self, no cast: every square after it
    Analysis = 34939,               // Lala->self: hands out the unseen-side debuffs
    CalculatedTrajectory = 34941,   // Lala->self, no damage in the recording
    StrategicStrike = 34942,        // Lala->player: tankbuster, hit only its target
    InfernoTheorem = 34943,         // Lala->self: raidwide
    FloralFigure = 34944,           // Lala->self: plants the flowers
    RollingSpout = 34945,           // Kapokapo->self, 4.9s cast: the flower's donut
    FaunalFigure = 34946,           // Lala->self: summons the golems
    FlailSmash = 34947,             // Rodiaki->self: caught everyone out to 47 yalms
    FlailSmash2 = 35436,            // the second form
    TargetedLight = 36060,          // Lala->self: the wind-up
    TargetedLightAOE = 36061,       // Helper->player, one cast each: the weak-side check
}

public enum SID : uint
{
    FrontUnseen = 3726,         // extra 0x297
    BackUnseen = 3727,          // extra 0x298
    RightUnseen = 3728,         // extra 0x299
    LeftUnseen = 3729,          // extra 0x29A

    ForwardMarch = 3715,        // the four that land twelve seconds ahead of the walk, one per player
    AboutFace = 3716,
    LeftFace = 3717,
    RightFace = 3718,
    ForcedMarch = 3719,         // the walk itself; its extra confirms the direction at the last moment
}

public enum IconID : uint
{
    RotateCW = 493,             // subtracts a quarter turn from the arrow you were given
    RotateCCW = 494,            // adds one
}

/// <summary>The 270-degree cleave, from the helper's cast: the boss's own wind-up always reads rotation 180.</summary>
sealed class ArcaneBlight(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ArcaneBlightAOE, new AOEShapeCone(60f, 135f.Degrees()));

/// <summary>Raidwides. Flail Smash is the add's and reaches the whole room.</summary>
sealed class InfernoTheorem(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.InfernoTheorem);

/// <inheritdoc cref="InfernoTheorem"/>
sealed class FlailSmash(ModuleBase module) : Components.RaidwideCasts(module, [(uint)AID.FlailSmash, (uint)AID.FlailSmash2]);

/// <summary>Hits only its target.</summary>
sealed class StrategicStrike(ModuleBase module) : Components.SingleTargetCast(module, (uint)AID.StrategicStrike);

/// <summary>
/// The flowers' donut. Its size is not on the sheet: the hole is 4y, the near end of what was measured (3.5-10.4y),
/// and the outer edge 15y (12.2-20.2y measured; flowers 17.9y apart must leave each other's holes free).
/// </summary>
sealed class RollingSpout(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RollingSpout, new AOEShapeDonut(4f, 15f));

/// <summary>
/// Targeted Light: turn the unseen side Analysis gave you toward the caster; it is not a gaze. The second set
/// turns the weak side a quarter by swapping the status 1.3s before the cast ends, so the status is read, not
/// the turn icon.
/// </summary>
sealed class TargetedLight(ModuleBase module) : Components.CastWeakpoint(
    module,
    (uint)AID.TargetedLightAOE,
    60f,
    (uint)SID.FrontUnseen,
    (uint)SID.BackUnseen,
    (uint)SID.LeftUnseen,
    (uint)SID.RightUnseen);

/// <summary>
/// Squares detonate along each arrow's line 1.2s apart and only the first of the set has a cast bar, so the
/// whole schedule is laid out when the arrows appear and timed from that cast. Dim arrows start one full bright
/// line later. The validator lists Bright Pulse as uncovered because nothing is added at the cast itself.
/// </summary>
sealed class ArcaneArray(ModuleBase module) : Components.GenericAOEs(module)
{
    /// <summary>Eight yalms square, centred on the cell rather than thrown forward from it.</summary>
    private static readonly AOEShapeRect Cell = new(4f, 4f, 4f);

    private const float Step = 8f;

    /// <summary>Squares per line: forty yalms of floor in eight-yalm steps.</summary>
    private const int Cells = 5;
    private const double Cadence = 1.2d;

    /// <summary>Only used if an arrow ever appears without the cast that times it.</summary>
    private const double Fallback = 11.8d;

    /// <summary>How long a square may outlive its predicted time before it is dropped unfired.</summary>
    private const double Lingers = 3d;

    /// <summary>Seconds the burned ground keeps bleeding after a set's last square; 9.4s measured.</summary>
    private const double Burns = 10d;

    /// <summary>The squares still to come, plus the ground burned and still bleeding.</summary>
    private readonly List<AOEInstance> active = [];

    /// <summary>Squares that have not gone off yet, each with the moment it will.</summary>
    private readonly List<AOEInstance> schedule = [];

    /// <summary>Squares that have gone off and are still a bleed line underfoot.</summary>
    private readonly List<WPos> burned = [];

    private DateTime burnedUntil;
    private readonly List<(bool Bright, WPos Origin, Angle Dir)> arrows = [];

    /// <summary>When the opening square lands. Stamped at the cast, never recomputed per frame.</summary>
    private DateTime first;

    private DateTime spawned;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.active);

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == (uint)AID.BrightPulseFirst)
            this.first = Module.CastFinishAt(cast);
    }

    public override void OnActorCreated(Actor actor)
    {
        var bright = actor.OID == (uint)OID.ArrowBright;
        if (!bright && actor.OID != (uint)OID.ArrowDim)
            return;

        // a set spawns in one frame; anything later is the next set and starts clean
        if (World.CurrentTime > this.spawned.AddSeconds(5d))
            this.arrows.Clear();
        this.spawned = World.CurrentTime;

        if (this.first <= World.CurrentTime)
            this.first = World.FutureTime(Fallback);

        this.arrows.Add((bright, actor.Position, actor.Rotation));
        this.Rebuild();
    }

    /// <summary>A square comes off the radar when its own pulse fires, not at its predicted time.</summary>
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is not ((uint)AID.BrightPulseFirst or (uint)AID.BrightPulseRest))
            return;

        var at = spell.SourcePos == default ? caster.Position : new WPos(spell.SourcePos.X, spell.SourcePos.Z);
        var i = this.schedule.FindIndex(a => (a.Origin - at).LengthSq() <= 1f);
        if (i >= 0)
            this.schedule.RemoveAt(i);

        if (!this.burned.Exists(b => (b - at).LengthSq() <= 1f))
            this.burned.Add(at);

        // every square pushes the whole set's expiry out, so the lines go out together
        this.burnedUntil = World.FutureTime(Burns);
    }

    /// <summary>The lines stay until the march ends, so a walk running past the ten seconds keeps the ground burning.</summary>
    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ForcedMarch && this.burned.Count != 0 && status.ExpireAt > this.burnedUntil)
            this.burnedUntil = status.ExpireAt;
    }

    public override void Update()
    {
        var now = World.CurrentTime;

        if (this.burned.Count != 0 && now > this.burnedUntil)
            this.burned.Clear();

        // the backstop, for a square whose pulse never arrives
        if (this.schedule.Count != 0)
            this.schedule.RemoveAll(a => a.Activation < now.AddSeconds(-Lingers));

        this.active.Clear();
        this.active.AddRange(this.schedule);
        for (var i = 0; i < this.burned.Count; ++i)
            this.active.Add(new(Cell, this.burned[i], default, now));   // burning now, not later
    }

    private void Rebuild()
    {
        this.schedule.Clear();

        var lead = 0;
        foreach (var arrow in this.arrows)
            if (arrow.Bright)
                lead = Math.Max(lead, Line(arrow).Count);

        foreach (var arrow in this.arrows)
        {
            var start = arrow.Bright ? 0 : lead;
            var cells = Line(arrow);
            for (var i = 0; i < cells.Count; ++i)
                this.schedule.Add(new(Cell, cells[i], default, this.first.AddSeconds((start + i) * Cadence)));
        }

        this.schedule.Sort(static (a, b) => a.Activation.CompareTo(b.Activation));
    }

    /// <summary>
    /// Every square from the arrow to the far wall. Counted, not tested against the arena: a module built while
    /// the boss walks to the middle has its centre off by yalms, and a bounds test would drop real squares.
    /// </summary>
    private static List<WPos> Line((bool Bright, WPos Origin, Angle Dir) arrow)
    {
        List<WPos> cells = [];
        var step = Step * arrow.Dir.ToDirection();
        var p = arrow.Origin;
        for (var i = 0; i < Cells; ++i, p += step)
            cells.Add(p);
        return cells;
    }
}

/// <summary>
/// Forced March walks a player along its facing, plus its arrow debuff, plus a quarter turn from the rotate icon
/// that follows. The total is known ten seconds ahead, so the facing is chosen: every facing is forbidden but
/// one whose walk stays on the floor and off the burned rows. Needs Face on.
/// </summary>
sealed class ForcedMarch : Components.GenericForcedMarch
{
    /// <summary>Seconds of walking, measured.</summary>
    private const float Walk = 3.1f;

    /// <summary>Yalms covered, rounded up from the longest measured (11.6).</summary>
    private const float Reach = 12f;

    /// <summary>Seconds from arrow to walk, measured.</summary>
    private const double Lead = 11.9d;

    private readonly Dictionary<ulong, Angle> arrows = [];
    private readonly Dictionary<ulong, Angle> turns = [];
    private DateTime walks;

    public ForcedMarch(ModuleBase module)
        : base(module, stopAtWall: true) => this.MovementSpeed = 3.9f;

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (Arrow(status.ID) is { } arrow)
        {
            this.arrows[actor.InstanceID] = arrow;
            this.turns.Remove(actor.InstanceID);   // the rotate icon has not landed yet
            this.walks = World.FutureTime(Lead);
        }
        else if (status.ID == (uint)SID.ForcedMarch)
        {
            this.turns.Remove(actor.InstanceID);
            this.arrows.Remove(actor.InstanceID);
            this.ActivateForcedMovement(actor, status.ExpireAt);
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ForcedMarch)
            this.DeactivateForcedMovement(actor);
    }

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        var rotate = iconID switch
        {
            (uint)IconID.RotateCW => -90f.Degrees(),
            (uint)IconID.RotateCCW => 90f.Degrees(),
            _ => default(Angle?),
        };

        if (rotate is { } turn && this.arrows.TryGetValue(actor.InstanceID, out var arrow))
            this.turns[actor.InstanceID] = arrow + turn;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (!this.turns.TryGetValue(actor.InstanceID, out var turn) || World.CurrentTime > this.walks)
            return;

        if (this.Facing(actor, turn) is not { } facing)
            return;

        // forbid every facing but that one, so the turn lands on it rather than a gaze margin short of it
        hints.ForbiddenDirections.Add(AimArc(facing, this.walks));
    }

    /// <summary>The facing whose walk (facing plus the turn) is survivable, or null if none is: one with room
    /// either side first, then the smallest turn.</summary>
    private Angle? Facing(Actor actor, Angle turn)
    {
        var array = Module.FindComponent<ArcaneArray>();
        return PickFacing(actor.Rotation, facing => this.Survivable(actor, facing + turn, array));
    }

    /// <summary>Does the whole walk stay on the floor and out of the burned rows?</summary>
    private bool Survivable(Actor actor, Angle heading, ArcaneArray? array)
    {
        var dir = heading.ToDirection();
        for (var d = 1f; d <= Reach; d += 1f)
        {
            var at = actor.Position + (d * dir);
            if (!Module.InBounds(at))
                return false;

            if (array == null)
                continue;

            foreach (ref readonly var aoe in array.ActiveAOEs(0, actor))
                if (aoe.Check(at))
                    return false;
        }

        return true;
    }

    /// <summary>The arrow you are given, before the rotate icon turns it.</summary>
    private static Angle? Arrow(uint status) => status switch
    {
        (uint)SID.ForwardMarch => default(Angle),
        (uint)SID.AboutFace => 180f.Degrees(),
        (uint)SID.LeftFace => 90f.Degrees(),
        (uint)SID.RightFace => -90f.Degrees(),
        _ => null,
    };
}

sealed class V3LalaStates : StateMachineBuilder
{
    public V3LalaStates(ModuleBase module) : base(module)
    {
        this.TrivialPhase()
            .ActivateOnEnter<ArcaneBlight>()
            .ActivateOnEnter<ArcaneArray>()
            .ActivateOnEnter<TargetedLight>()
            .ActivateOnEnter<StrategicStrike>()
            .ActivateOnEnter<RollingSpout>()
            .ActivateOnEnter<ForcedMarch>()
            .ActivateOnEnter<InfernoTheorem>()
            .ActivateOnEnter<FlailSmash>()
            // BossmodReborn's components for what this module was never written for (see V033TheLala.cs)
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V033TheLala.AeroII>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V033TheLala.VolcanicCoordinates>();
    }
}

/// <summary>
/// The duty puts its bosses in whichever room the route picked, so the centre is a step along the boss's spawn
/// facing: Lala spawns 5.79y short of the middle. A module built mid-fight places the floor several yalms out.
/// The floor is the 40y square the arrows' 8y grid covers.
/// </summary>
[ModuleInfo(CFCID = 961u, PrimaryActorOID = (uint)OID.Boss, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva, from a recording")]
public sealed class V3Lala(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, (primary.Position + (5.79f * primary.Rotation.ToDirection())).Quantized(), new ArenaBoundsSquare(20f));
