// Pilgrim's Traverse trash: the casts whose shape the sheet gets wrong; the rest is left to the cast-bar guess.
// Side and rear cleaves are drawn straight down the cast's own rotation, which already points where it hits.
// Second hits with no cast bar and the rings' true holes are BossmodReborn's; the larger sizes are Splatoon's.
// Rolling Barrage and Incinerating Lahar are drawn less the ground a wall hides from the caster (live only).
// Not covered: Forgiven Grudge's line-of-sight cast, the Talos and Stone Eater leaps, and Tempestuous Temper and
// Lightning Bolt beyond the sheet's 8y (Splatoon draws 12 and 10).
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Dawntrail.DeepDungeon.PilgrimsTraverse.Trash;

public enum AID : uint
{
    LeftTentacle1 = 41780, // 180-degree half on the mob's left, aimed by the cast itself (see the table); the sheet says range 60
    RightTentacle1 = 41782,
    LeftTentacle2 = 44690,
    RightTentacle2 = 44691,
    EarthenAuger = 42091, // Traverse Sand Serpent: range 3-30, 270 degrees round its front
    MasterOfLevin = 44732, // Traverse Howler: range 5-30 donut
    WhorlOfHurt = 44729, // the bird of 51-60: donut, 8-28 by Splatoon, 25 by the sheet
    RightSidedShockwave = 42214, // Forgiven Riot: right half, then its left half
    RightSideHit = 42215, // the right half with no cast: Left-sided Shockwave's second hit
    LeftSidedShockwave = 42216,
    LeftSideHit = 42217, // and the left half, Right-sided's
    GrowingCirclesOfAblution = 42578, // Forgiven Spite: a 10y circle, then a 10-40 donut
    GrowingCirclesOfAblutionSecond = 42749,
    ShrinkingCirclesOfAblution = 42748, // the donut first, then the circle
    ShrinkingCirclesOfAblutionSecond = 42746,
    HailOfHeels = 44759, // Forgiven Arrogance: the cast, then three more of the same cone
    HailOfHeelsRepeat = 44760,
    PeripheralLasers = 44758, // Forgiven Vanity: range 5-60 donut
    Accelerate = 42516, // leaps to a place (6y circle), then a 5-10 donut round where it landed
    Subduction = 42517,
    SmolderingScales = 42212, // Traverse Monitor: spikes
    ClawAndTail = 43132, // Traverse Cama: a line in front, then its tail behind
    ClawAndTailSecond = 43131,
    Moatmaker = 40558, // the stone soldier of 36-39: 9y round it, then 15y two seconds later
    Bellows = 44293, // Invoked Humbaba: 120 degrees by Splatoon; the sheet has no angle and the guess drew 90
    TailBlow = 44786, // Invoked Cerberus: 90 degrees behind
    LithicBreath = 44508, // Invoked Dahak: 120 degrees, 40y by Splatoon; the sheet says 90 and 28
    HoneyedLeft = 44357, // Invoked Sawtooth: 180 degrees centred 135 to the mob's left
    HoneyedRight = 44358, // and to its right
    RightSmite = 44345, // Invoked Gusion: a 20y strip along its right side, then (44348, no cast) its left
    LeftSmite = 44347, // and the left strip, then (44346) the right
    RightSmiteSecond = 44346,
    LeftSmiteSecond = 44348,
    HeavySmash = 44342, // Traverse Warg: 10y by Splatoon, 6 by the sheet
    AuthoritysEdgeRight = 44509, // Invoked Acheron: its right half; the sheet's cone is 90 degrees
    AuthoritysEdgeLeft = 44510,
    PassionsHeat = 43322, // Invoked Succubus: a 10y circle on one player; everyone in it gets Pyretic
    RollingBarrage = 42523, // Forgiven Corruption: a 16s cast, 45y round it, stopped by walls
    IncineratingLahar = 43133, // Invoked Baal: the same over 46y; kills
}

public enum SID : uint
{
    BlazeSpikes = 4579,
    Pyretic = 960,
}

public abstract class PTTrash : ZoneModule
{
    /// <summary>How long Smoldering Scales' spikes are trusted to last if their status is never seen to go.</summary>
    private const double SpikesSeconds = 10d;

    // Invoked Dahak's Tail Drive (44507) has no cast bar: the sheet's 30y from the mob's edge, drawn 120 degrees wide
    // as Splatoon measures Lithic Breath, not the sheet's 90. The mob runs past a toon that goes to meet it, so the
    // cone is also drawn from the toon it is running at, back along its way, until it has arrived.
    private const uint InvokedDahak = 0x49A6;
    private const float TailDriveArrived = 5f;
    private static readonly AOEShapeCone TailDrive = new(33.5f, 60f.Degrees());

    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        // The cast's own rotation already points at the side it hits, 90 degrees off the mob's facing.
        [(uint)AID.LeftTentacle1] = new(Cone(60f, 90f)),
        [(uint)AID.LeftTentacle2] = new(Cone(60f, 90f)),
        [(uint)AID.RightTentacle1] = new(Cone(60f, 90f)),
        [(uint)AID.RightTentacle2] = new(Cone(60f, 90f)),
        [(uint)AID.EarthenAuger] = new(_ => new AOEShapeDonutSector(3f, 30f, 135f.Degrees())),
        [(uint)AID.MasterOfLevin] = new(Donut(5f, 30f)),
        // the sheet's outer edge is 25 and Splatoon's 28, its hole 8 and the guess's 6: the larger danger of each
        [(uint)AID.WhorlOfHurt] = new(Donut(6f, 28f)),
        // Forgiven Riot: the cast faces the half it hits; the other half follows 2.6s later with no cast.
        [(uint)AID.RightSidedShockwave] = new(Cone(30f, 90f), new CastCorrections.FollowUp(Cone(30f, 90f, 90f), 4d, (uint)AID.LeftSideHit)),
        [(uint)AID.LeftSidedShockwave] = new(Cone(30f, 90f), new CastCorrections.FollowUp(Cone(30f, 90f, -90f), 4d, (uint)AID.RightSideHit)),
        [(uint)AID.GrowingCirclesOfAblution] = new(Circle(10f), new CastCorrections.FollowUp(Donut(10f, 40f), 5d, (uint)AID.GrowingCirclesOfAblutionSecond)),
        [(uint)AID.ShrinkingCirclesOfAblution] = new(Donut(10f, 40f), new CastCorrections.FollowUp(Circle(10f), 5d, (uint)AID.ShrinkingCirclesOfAblutionSecond)),
        [(uint)AID.HailOfHeels] = new(Cone(8f, 90f), new CastCorrections.FollowUp(Cone(8f, 90f), 8d, (uint)AID.HailOfHeelsRepeat, 3)),
        [(uint)AID.PeripheralLasers] = new(Donut(5f, 60f)),
        [(uint)AID.Accelerate] = new(Circle(6f), new CastCorrections.FollowUp(Donut(5f, 10f), 4d, (uint)AID.Subduction)),
        // The second hit (43131) is a 120-degree tail sweep behind, about 3s after the cast, as in Nagumo's preset.
        [(uint)AID.ClawAndTail] = new(Rect(8f, 1.5f), new CastCorrections.FollowUp(Cone(10f, 60f, 180f), 3.5d, (uint)AID.ClawAndTailSecond)),
        // Nagumo's script: a second, wider circle about 2s after the cast lands. Three presets draw it at 15y.
        [(uint)AID.Moatmaker] = new(a => new AOEShapeCircle(9f + a.HitboxRadius), new CastCorrections.FollowUp(Circle(15f), 2.5d)),
        [(uint)AID.Bellows] = new(Cone(25f, 60f)),
        [(uint)AID.TailBlow] = new(Cone(19f, 45f)),
        [(uint)AID.LithicBreath] = new(Cone(40f, 60f)),
        [(uint)AID.HoneyedLeft] = new(Cone(30f, 90f)),
        [(uint)AID.HoneyedRight] = new(Cone(30f, 90f)),
        // The cast is aimed at a point 40y behind the mob and 10y to the side it hits, so the sheet's 80 by 20 line
        // from there is a strip along that side. The other side follows 3.1s later with no cast; its reach is not
        // measured, so it is drawn as the same strip mirrored.
        [(uint)AID.RightSmite] = new(_ => SmiteStrip, new CastCorrections.FollowUp(_ => SmiteLeftSide, 3.5d, (uint)AID.LeftSmiteSecond)),
        [(uint)AID.LeftSmite] = new(_ => SmiteStrip, new CastCorrections.FollowUp(_ => SmiteRightSide, 3.5d, (uint)AID.RightSmiteSecond)),
        [(uint)AID.HeavySmash] = new(Circle(10f)),
        [(uint)AID.AuthoritysEdgeRight] = new(Cone(40f, 90f)),
        [(uint)AID.AuthoritysEdgeLeft] = new(Cone(40f, 90f)),
    };

    // a cone or a line starts at a large mob's edge, as in the guess; a circle or a ring is measured from its centre
    // A toon's own half yalm counts, so each strip is drawn 1.5y over the mob's line.
    private static readonly AOEShapeRect SmiteStrip = new(80f, 11.5f); // from the cast's own point
    private static readonly AOEShapeRect SmiteLeftSide = new(20f, 40f, 1.5f, 90f.Degrees()); // from the mob, sideways
    private static readonly AOEShapeRect SmiteRightSide = new(20f, 40f, 1.5f, -90f.Degrees());

    private static Func<Actor, AOEShape> Cone(float radius, float halfAngle, float offset = 0f) => a => new AOEShapeCone(radius + a.HitboxRadius, halfAngle.Degrees(), offset.Degrees());
    private static Func<Actor, AOEShape> Rect(float length, float halfWidth, float offset = 0f) => a => new AOEShapeRect(length + a.HitboxRadius, halfWidth, 0f, offset.Degrees());
    private static Func<Actor, AOEShape> Circle(float radius) => _ => new AOEShapeCircle(radius);
    private static Func<Actor, AOEShape> Donut(float inner, float outer) => _ => new AOEShapeDonut(inner, outer);

    // Passions' Heat: Pyretic kills on the first action or move, and the status shows half a second after it is decided.
    private const float HeatRadius = 10f;
    /// <summary>Drawn a yalm wider than it is: it is centred on a toon who may still be moving.</summary>
    private const float HeatDrawn = HeatRadius + 1f;
    /// <summary>Counted as caught half a yalm outside it: the server's idea of where a toon stands runs late.</summary>
    private const float HeatCaught = HeatRadius + 0.5f;
    /// <summary>The toon it is on stops this long before the cast bar's end, which is itself 0.3s before the cast goes off.</summary>
    private const double HeatLead = 0.5d;
    /// <summary>A toon walking out has to be clear this long before the cast goes off, or it stops where it is.</summary>
    private const float HeatClearBy = 0.3f;
    /// <summary>How long after the cast a toon it caught stays stopped while the status has yet to show.</summary>
    private const double HeatBridge = 1.5d;

    // Stopped by walls; Invoked Baal casts Incinerating Lahar from the next room with nobody fighting it. The sheet's
    // radius is measured from the mob's edge, which is unconfirmed.
    private static readonly IReadOnlyDictionary<uint, SightCasts.Entry> BehindWalls = new Dictionary<uint, SightCasts.Entry>
    {
        [(uint)AID.RollingBarrage] = new(45f),
        [(uint)AID.IncineratingLahar] = new(46f),
    };

    private readonly CastCorrections casts;
    private readonly SightCasts sight;
    private readonly List<Actor> heatCasters = [];
    private (WPos Centre, ulong Target, DateTime Until)? heatLanded;
    private readonly Dictionary<ulong, DateTime> spiked = [];
    private readonly EventSubscriptions subscriptions;

    protected PTTrash(WorldState ws) : base(ws)
    {
        this.casts = new CastCorrections(ws, Table);
        this.sight = new SightCasts(ws, BehindWalls);
        this.subscriptions = new(
            ws.Actors.CastStarted.Subscribe(actor =>
            {
                if (actor.CastInfo?.Action.ID == (uint)AID.PassionsHeat && !this.heatCasters.Contains(actor))
                    this.heatCasters.Add(actor);
            }),
            ws.Actors.CastFinished.Subscribe((actor, cast) =>
            {
                if (cast.Action.ID == (uint)AID.SmolderingScales)
                    this.spiked[actor.InstanceID] = ws.FutureTime(SpikesSeconds);
                this.heatCasters.Remove(actor);
            }),
            ws.Actors.CastEvent.Subscribe((actor, ev) =>
            {
                if (ev.Action.ID == (uint)AID.PassionsHeat && ws.Actors.Find(ev.MainTargetID) is { } target)
                    this.heatLanded = (target.Position, target.InstanceID, ws.FutureTime(HeatBridge));
            }),
            ws.Actors.StatusLose.Subscribe((actor, index) =>
            {
                if (actor.Statuses[index].ID == (uint)SID.BlazeSpikes)
                    this.spiked.Remove(actor.InstanceID);
            }),
            ws.Actors.Removed.Subscribe(actor =>
            {
                this.spiked.Remove(actor.InstanceID);
                this.heatCasters.Remove(actor);
            }));
    }

    protected override void Dispose(bool disposing)
    {
        this.casts.Dispose();
        this.sight.Dispose();
        this.subscriptions.Dispose();
        base.Dispose(disposing);
    }

    // the guess draws Passions' Heat where its target stood when the cast began, and the circle follows the target
    public override bool ReplacesGuess(uint action) => action == (uint)AID.PassionsHeat || this.casts.Replaces(action) || this.sight.Replaces(action);

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        this.casts.AddForbiddenZones(hints);
        this.sight.AddForbiddenZones(player, hints);
        this.AddPassionsHeat(player, hints);

        // Tail Drive has no cast: behind a fighting Dahak is forbidden, and so is the lane to the toon it is running at.
        foreach (var a in World.Actors)
        {
            if (a.OID != InvokedDahak || !a.InCombat || a.IsDeadOrDestroyed)
                continue;
            hints.AddForbiddenZone(TailDrive, a.Position, a.Rotation + 180f.Degrees());
            if (a.TargetID != player.InstanceID && World.Actors.Find(a.TargetID) is { IsDeadOrDestroyed: false } target)
            {
                var back = a.Position - target.Position;
                if (back.LengthSq() > TailDriveArrived * TailDriveArrived)
                    hints.AddForbiddenZone(TailDrive, target.Position, Angle.FromDirection(back));
            }
        }

        // Spikes hurt whoever hits the mob: leave it alone while they are up, by the status or else by the timer.
        var now = World.CurrentTime;
        foreach (var e in hints.PotentialTargets)
        {
            var a = e.Actor;
            if (a.FindStatus((uint)SID.BlazeSpikes) != null || this.spiked.TryGetValue(a.InstanceID, out var until) && now < until)
                e.Priority = AIHints.Enemy.PriorityForbidden;
        }
    }

    private void AddPassionsHeat(Actor player, AIHints hints)
    {
        var now = World.CurrentTime;
        foreach (var caster in this.heatCasters)
        {
            if (caster.IsDeadOrDestroyed || caster.CastInfo is not { } cast || cast.Action.ID != (uint)AID.PassionsHeat)
                continue;
            if (cast.TargetID == player.InstanceID)
            {
                // nothing to walk out of: it is on this toon. Stop before it lands.
                hints.AddSpecialMode(AIHints.SpecialMode.Pyretic, World.FutureTime(cast.RemainingTime - HeatLead));
            }
            else if (World.Actors.Find(cast.TargetID) is { IsDeadOrDestroyed: false } target)
            {
                hints.AddForbiddenZone(new AOEShapeCircle(HeatDrawn), target.Position, default, World.FutureTime(cast.NPCRemainingTime));
                // No time left to walk clear: being hit standing still is survivable, being hit walking is not.
                var reach = (player.Position - target.Position).Length() + ArenaPathfinder.DefaultMoveSpeed * (cast.NPCRemainingTime - HeatClearBy);
                if (reach < HeatCaught)
                    hints.AddSpecialMode(AIHints.SpecialMode.Pyretic, now);
            }
        }

        var caught = this.heatLanded is { } landed && now < landed.Until
            && (landed.Target == player.InstanceID || player.Position.InCircle(landed.Centre, HeatCaught));
        if (caught || player.FindStatus((uint)SID.Pyretic) != null)
            hints.AddSpecialMode(AIHints.SpecialMode.Pyretic, now);
    }
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1032)]
public sealed class PT10Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1033)]
public sealed class PT20Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1034)]
public sealed class PT30Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1035)]
public sealed class PT40Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1036)]
public sealed class PT50Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1037)]
public sealed class PT60Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1038)]
public sealed class PT70Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1039)]
public sealed class PT80Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1040)]
public sealed class PT90Trash(WorldState ws) : PTTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 1041)]
public sealed class PT100Trash(WorldState ws) : PTTrash(ws);
