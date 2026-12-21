using System;
using System.Globalization;

namespace Minerva;

/// <summary>Why the dodge wanted to move this frame -- or did not.</summary>
public enum DodgeReason : byte
{
    None = 0,
    /// <summary>Standing here gets hit within the horizon.</summary>
    Danger = 1,
    /// <summary>Safe, but out of the uptime band (range) and walking back.</summary>
    Uptime = 2,
    /// <summary>Safe and in range, but on the wrong side for the requested positional.</summary>
    Positional = 3,
    /// <summary>Wanted to move and found nowhere reachable and safe in time.</summary>
    NoSafeSpot = 4,
    /// <summary>Standing on ground that will fire, with time to spare: stepping off it while the step is short.</summary>
    Clearing = 5,
    /// <summary>Safe where it stands, but not where the module asked it to stand: taking up an assigned spot.</summary>
    Positioning = 6,
    /// <summary>Safe, and walking the path a quest battle script laid out: the next room, the next thing to click.</summary>
    Travel = 7,
}

/// <summary>What stopped a wanted move from being steered, if anything.</summary>
public enum DodgeBlocker : byte
{
    None = 0,
    /// <summary>No boss module and nothing guessable: the dodge had no picture of the fight at all.</summary>
    NoModule = 1,
    /// <summary>Auto-move is off; the radar showed the spot and nobody walked there.</summary>
    AutoDodgeOff = 2,
    /// <summary>A stand-still mechanic forbade moving.</summary>
    MustNotMove = 3,
    /// <summary>A rotation's hold (hardcast, raise) kept the character still.</summary>
    Hold = 4,
    /// <summary>No movement controller could move anyone: hook signature outdated and no navmesh.</summary>
    NoController = 5,
    /// <summary>A gaze resolves within the next moment: a step turns the character along its walk, so it holds.</summary>
    Gaze = 6,
    /// <summary>The character is hardcasting on ground that is not yet lethal; the cast was left to finish.</summary>
    Casting = 7,
    /// <summary>Stunned, asleep, bound or petrified: the game ignores movement, whoever asks for it.</summary>
    Incapacitated = 8,
    /// <summary>A duty runner (Theseus, Odysseus) was walking a route of its own, and only danger takes the feet from it.</summary>
    RunnerPath = 9,
    /// <summary>The last walk did not move the character, so walks for uptime and positionals stand down a moment
    /// (<see cref="StuckWalk"/>).</summary>
    Stuck = 10,
}

/// <summary>
/// A walk the mover reports running but that does not move the character, which leaves it casting nothing. After
/// <see cref="NoProgressSeconds"/> without <see cref="ProgressYalms"/> of progress, walks for uptime and
/// positionals stand down for <see cref="StandDownSeconds"/>; danger still moves.
/// </summary>
public sealed class StuckWalk
{
    public const double NoProgressSeconds = 1.5d;
    public const float ProgressYalms = 0.3f;
    public const double StandDownSeconds = 4d;

    private WPos from;
    private DateTime since;
    private DateTime until;

    /// <summary>Whether uptime and positional walks are standing down.</summary>
    public bool StandingDown(DateTime now) => now < this.until;

    /// <summary>Note this frame: <paramref name="walking"/> when a walk was issued. True on the frame it is found stuck.</summary>
    public bool Observe(bool walking, WPos position, DateTime now)
    {
        if (!walking || (position - this.from).LengthSq() > ProgressYalms * ProgressYalms)
        {
            this.from = position;
            this.since = now;
            return false;
        }
        if ((now - this.since).TotalSeconds < NoProgressSeconds)
            return false;
        this.until = now.AddSeconds(StandDownSeconds);
        this.from = position;
        this.since = now;
        return true;
    }

    /// <summary>Call off the stand-down just begun: the walk gets another way there (<see cref="MeshWalk.Replan"/>).</summary>
    public void Resume() => this.until = default;
}

/// <summary>
/// A dodge that does not move the character: a wall Minerva does not know about (Pilgrim's Traverse floor 91).
/// After <see cref="NoProgressSeconds"/> and <see cref="NoProgressFrames"/> frames without progress the heading is
/// blocked by a slab of unwalkable ground, kept for <see cref="BlockSeconds"/>. Only a dodge that had walked
/// <see cref="MinWalkYalms"/> counts: a character that never moved may be rooted, and a slab would trap it.
/// </summary>
public sealed class StuckDodge
{
    /// <summary>Walking covers three yalms in this long; a mover's first frames and a rotation's weave are shorter.</summary>
    public const double NoProgressSeconds = 0.5d;

    /// <summary>And at least this many frames, so one long frame is not a wall.</summary>
    public const int NoProgressFrames = 6;

    public const float ProgressYalms = 0.3f;
    public const float MinWalkYalms = 1f;
    public const float SlabHalfWidth = 12f;
    public const float SlabDepth = 30f;
    public const float GapYalms = 0.25f;
    public const double BlockSeconds = 4d;
    public const int MaxBlocks = 4;

    private readonly List<(WPos Origin, WDir Heading, DateTime Until)> blocks = [];
    private bool active;
    private WPos from;
    private DateTime since;
    private int frames;
    private float walked;

    /// <summary>Headings blocked right now.</summary>
    public int Count => this.blocks.Count;

    /// <summary>
    /// True on a frame the dodge has gone <see cref="NoProgressSeconds"/> without moving the character, whether or
    /// not that makes a block: the navmesh can then be asked for its own way out (<see cref="MeshEscape.Replan"/>).
    /// </summary>
    public bool Stalled { get; private set; }

    /// <summary>
    /// Note this frame. <paramref name="dodging"/>: a steer away from danger went out through a mover that reports
    /// it is driving, and nothing is holding the character. True on the frame a heading is blocked.
    /// </summary>
    public bool Observe(bool dodging, WPos position, WPos steer, DateTime now)
    {
        this.Stalled = false;
        if (!dodging)
        {
            this.active = false;
            return false;
        }
        if (!this.active)
        {
            this.active = true;
            this.from = position;
            this.since = now;
            this.frames = 0;
            this.walked = 0f;
            return false;
        }
        var step = (position - this.from).Length();
        if (step > ProgressYalms)
        {
            this.walked += step;
            this.from = position;
            this.since = now;
            this.frames = 0;
            return false;
        }
        if (++this.frames < NoProgressFrames || (now - this.since).TotalSeconds < NoProgressSeconds)
            return false;

        this.since = now;
        this.frames = 0;
        var to = steer - position;
        var d = to.Length();
        // not a dodge that was under way, or the last half-yalm, which is the follower's to finish (FinalApproach)
        this.Stalled = d > FinalApproach.FollowerStops + 0.25f;
        if (this.walked < MinWalkYalms || !this.Stalled)
            return false;
        var heading = to / d;
        var origin = position + (heading * GapYalms);
        var until = now.AddSeconds(BlockSeconds);
        for (var i = 0; i < this.blocks.Count; ++i)
        {
            // the same wall again: the block stands longer, and one is enough
            if ((this.blocks[i].Origin - origin).LengthSq() < 1f && this.blocks[i].Heading.Dot(heading) > 0.9f)
            {
                this.blocks[i] = (this.blocks[i].Origin, this.blocks[i].Heading, until);
                return false;
            }
        }
        if (this.blocks.Count >= MaxBlocks)
            this.blocks.RemoveAt(0);
        this.blocks.Add((origin, heading, until));
        return true;
    }

    /// <summary>Put the blocked headings into this frame's hints as ground that cannot be walked.</summary>
    public void Apply(AIHints hints, DateTime now)
    {
        for (var i = this.blocks.Count - 1; i >= 0; --i)
        {
            if (this.blocks[i].Until <= now)
                this.blocks.RemoveAt(i);
            else
                hints.TemporaryObstacles.Add(new SDRect(this.blocks[i].Origin, this.blocks[i].Heading, SlabDepth, 0f, SlabHalfWidth));
        }
    }

    /// <summary>A new zone: its walls are not the last one's.</summary>
    public void Clear() => this.blocks.Clear();
}

/// <summary>
/// The last moments of a gaze, when no walk may run: a step turns the character along its walk. Ask this rather
/// than comparing the countdown, which is NaN when no gaze is coming.
/// </summary>
public static class GazeHold
{
    public const float Seconds = 0.6f;

    public static bool Holds(float secondsUntilGaze) => secondsUntilGaze <= Seconds;
}

/// <summary>
/// The last half-yalm of a walk. A follower calls a point reached half a yalm short of it, too far in a gap
/// thinner than that (Elm Gigas: 0.8y between two Inspirited Crosswinds arms). So while that close the steer is
/// aimed a yalm on through the point, until the character is within <see cref="Reached"/> of it.
/// </summary>
public static class FinalApproach
{
    /// <summary>How close to its target a follower stops, in yalms.</summary>
    public const float FollowerStops = 0.5f;

    /// <summary>How close is close enough for us: a couple of frames of walking, so the walk cannot step over it.</summary>
    public const float Reached = 0.2f;

    /// <summary>Where to steer to end within <see cref="Reached"/> of <paramref name="target"/>.</summary>
    public static WPos Aim(WPos here, WPos target)
    {
        var to = target - here;
        var d = to.Length();
        return d <= Reached || d > FollowerStops + 0.25f ? target : here + (to / d * (FollowerStops + 0.5f));
    }
}

/// <summary>Which mover a steer went through.</summary>
public enum Mover : byte
{
    None = 0,
    /// <summary>The raw input override.</summary>
    Hook = 1,
    /// <summary>The navmesh plugin steering straight at a point.</summary>
    NavSteer = 2,
    /// <summary>The navmesh plugin walking a handed-over path.</summary>
    NavPath = 3,
    /// <summary>The navmesh plugin walking a route with heights: a quest battle's, or the mesh's way round a wall.</summary>
    NavTravel = 4,
}

/// <summary>
/// When a dodge needs Sprint: the way out is longer than walking covers before the ground under the character fires.
/// Eale's Arresting Gaze: the way out of the cone is 18.4y with 2.9s left; walking covers 17.4y, Sprint (+30%) about 22y.
/// </summary>
public static class DodgeSprint
{
    /// <summary>Ask once the walk needs more than this share of the time left.</summary>
    public const float Slack = 0.85f;

    /// <summary>Only for ground firing within this many seconds; further off, walking still has time to work.</summary>
    public const float Horizon = 6f;

    public static bool Wanted(float escapeDistance, float secondsLeft, float moveSpeed)
        => secondsLeft > 0f && secondsLeft <= Horizon && escapeDistance > secondsLeft * moveSpeed * Slack;

    /// <summary>How long an ask stands once made, while the dodge is still under way.</summary>
    public const double HoldSeconds = 2d;

    /// <summary>
    /// Whether to ask this frame. Once wanted, the ask holds for <see cref="HoldSeconds"/> while the dodge is under
    /// way: a step later the walk is back under the threshold, and one frame is too short to act on.
    /// </summary>
    public static bool Holds(bool wantedNow, bool dodging, DateTime now, ref DateTime askedUntil)
    {
        if (!dodging)
        {
            askedUntil = default;
            return false;
        }
        if (wantedNow)
            askedUntil = now.AddSeconds(HoldSeconds);
        return now < askedUntil;
    }

    /// <summary>The walk to <paramref name="spot"/>: along its route when it has one, else straight.</summary>
    public static float EscapeDistance(WPos from, SafeSpot spot)
    {
        if (spot.Route is not { Count: > 0 } route)
            return (spot.Target - from).Length();
        var total = 0f;
        var at = from;
        foreach (var p in route)
        {
            total += (p - at).Length();
            at = p;
        }
        return total;
    }
}

/// <summary>
/// Whose route the navmesh follower is walking. Ariadne has one follower and no notion of an owner: a steer or a
/// path from anyone replaces whatever it held, and <c>ariadne.PathIsRunning</c> stays up either way.
/// </summary>
public static class FollowerOwnership
{
    /// <summary>
    /// Does the follower still hold what Minerva last gave it? The follower arguments are null where the backend
    /// cannot say; then it is ours if we issued something. A steer is ours while the follower is steering; a path
    /// while it holds no more waypoints than we handed it and, where it reports its remaining length, that matches
    /// ours (<see cref="Remaining"/>) to within <see cref="RemainingSlackYalms"/>.
    /// </summary>
    public static bool Owns(Mover mode, bool issued, bool? followerSteering, int? followerWaypoints, int issuedWaypoints,
        float? followerRemaining = null, float? ownRemaining = null)
        => issued && mode switch
        {
            Mover.NavSteer => followerSteering ?? true,
            Mover.NavPath or Mover.NavTravel => followerSteering != true && (followerWaypoints is not { } n || n <= issuedWaypoints)
                && !(followerRemaining is { } theirs && ownRemaining is { } ours && theirs >= 0f && MathF.Abs(theirs - ours) > RemainingSlackYalms),
            _ => false,
        };

    /// <summary>Slack for a follower that drops a waypoint between the two questions.</summary>
    public const float RemainingSlackYalms = 0.75f;

    /// <summary>
    /// The length left on the path Minerva handed over, as the follower measures its own: from the character to the
    /// first waypoint still held, then along the rest. Null when <paramref name="held"/>, the follower's waypoint
    /// count, says nothing (none held, or more than were handed over).
    /// </summary>
    public static float? Remaining(System.Numerics.Vector3 at, System.Collections.Generic.IReadOnlyList<System.Numerics.Vector3>? issued, int? held)
    {
        if (issued == null || held is not { } n || n <= 0 || n > issued.Count)
            return null;
        var first = issued.Count - n;
        var total = (issued[first] - at).Length();
        for (var i = first + 1; i < issued.Count; ++i)
            total += (issued[i] - issued[i - 1]).Length();
        return total;
    }

    /// <summary>A route is running that Minerva did not issue: a runner owns positioning, and only danger takes over.</summary>
    public static bool Foreign(bool pathRunning, bool ours) => pathRunning && !ours;
}

/// <summary>
/// What the dodge decided at one moment: did it want to move, to where, why, and what stopped it. Recorded into
/// the replay (<see cref="OpDodgeDecision"/>) so a hit taken can be explained from the log.
/// </summary>
public readonly record struct DodgeDecision(bool NeedToMove, bool Found, WPos Target, DodgeReason Reason, DodgeBlocker Blocker, bool Steering)
{
    /// <summary>True once a recorded decision has been applied; the default is "nothing known yet".</summary>
    public bool Known { get; init; }

    /// <summary>Minerva asked for Sprint (<see cref="DodgeSprint"/>, published as <c>Minerva.Hints.WantSprint</c>).</summary>
    public bool Sprint { get; init; }

    /// <summary>A gaze was up: the hints carried forbidden directions this frame.</summary>
    public bool GazeUp { get; init; }

    /// <summary>Minerva issued a facing this frame (Face is on and a safe heading existed).</summary>
    public bool Turning { get; init; }

    /// <summary>Which mover the steer went through.</summary>
    public Mover Mover { get; init; }

    /// <summary>The mover reported it was actually driving. A steer with this false never became motion.</summary>
    public bool MoverBusy { get; init; }

    /// <summary>The mover fields were recorded (older logs have none).</summary>
    public bool MoverKnown { get; init; }

    /// <summary>The enemy the walk back to uptime was aimed at this frame (0 = none).</summary>
    public ulong UptimeTargetID { get; init; }

    /// <summary>The uptime target was recorded (logs before recorder revision 3 have none).</summary>
    public bool UptimeTargetKnown { get; init; }

    /// <summary>The navmesh follower was walking a path Minerva did not hand it: another plugin had the feet.</summary>
    public bool ForeignPath { get; init; }

    /// <summary>Yalms that path had left when it was first seen; 0 when the follower could not say.</summary>
    public float ForeignRemaining { get; init; }

    /// <summary>
    /// The steer Minerva handed the follower last tick was gone when this tick came to renew it, with the character
    /// not yet there. Held a second so it does not flicker.
    /// </summary>
    public bool FollowerTaken { get; init; }

    /// <summary>One line for a live readout: what the dodge is doing right now.</summary>
    public string Describe(float distanceToTarget)
    {
        var dist = distanceToTarget.ToString("0.0", CultureInfo.InvariantCulture);
        if (this.Blocker == DodgeBlocker.NoModule)
            return "no module and nothing guessable";
        if (!this.NeedToMove)
            return "safe where you stand" + this.GazeSuffix + this.ForeignSuffix;
        if (!this.Found)
            return "wants to move -- no safe spot reachable in time";
        var why = this.Reason switch
        {
            DodgeReason.Danger => "danger",
            DodgeReason.Uptime => "regaining uptime",
            DodgeReason.Clearing => "clearing ground that will fire",
            DodgeReason.Positioning => "taking up an assigned spot",
            DodgeReason.Positional => "positional",
            DodgeReason.Travel => "walking the duty's route",
            _ => "move",
        };
        return this.Blocker switch
        {
            DodgeBlocker.None when this.Steering => $"steering to a safe spot {dist}y away ({why})" + (this.MoverKnown && !this.MoverBusy ? " -- mover idle" : ""),
            DodgeBlocker.AutoDodgeOff => $"safe spot {dist}y away ({why}) -- auto-move is off",
            DodgeBlocker.MustNotMove => $"safe spot {dist}y away ({why}) -- holding: stand-still mechanic",
            DodgeBlocker.Hold => $"safe spot {dist}y away ({why}) -- holding for a rotation's cast",
            DodgeBlocker.NoController => $"safe spot {dist}y away ({why}) -- no movement controller",
            DodgeBlocker.Gaze => $"safe spot {dist}y away ({why}) -- holding still: a gaze resolves in under a second",
            DodgeBlocker.Casting => $"safe spot {dist}y away ({why}) -- hardcasting; the ground is not lethal yet, so the cast is left to finish",
            DodgeBlocker.Incapacitated => $"safe spot {dist}y away ({why}) -- stunned, asleep or bound: the game will not move you",
            DodgeBlocker.RunnerPath => $"safe spot {dist}y away ({why}) -- yielding to a duty runner's own route",
            DodgeBlocker.Stuck => $"safe spot {dist}y away ({why}) -- the last walk did not move you; standing down so the rotation can cast",
            _ => $"safe spot {dist}y away ({why}) -- not steering",
        } + this.GazeSuffix;
    }

    private string GazeSuffix => !this.GazeUp ? "" : this.Turning ? " -- gaze up, turning away" : " -- gaze up, not turning (Face off)";

    private string ForeignSuffix => this.FollowerTaken ? " -- the navmesh follower keeps losing Minerva's steer (another plugin stops or replaces it)"
        : !this.ForeignPath ? ""
        : this.ForeignRemaining > 0f ? string.Create(CultureInfo.InvariantCulture, $" -- another plugin's path in the navmesh ({this.ForeignRemaining:0}y left when seen)")
        : " -- another plugin's path in the navmesh";

    /// <summary>The answer to "why did I eat that", given whether the module had drawn anything for the hit and how
    /// far the chosen spot was.</summary>
    public string Explain(bool drawn, float distanceToTarget)
    {
        var dist = distanceToTarget.ToString("0.0", CultureInfo.InvariantCulture);
        if (!drawn)
            return "Minerva drew nothing for this: the module has no component for it, so no dodge was possible (module gap).";
        if (!this.Known)
            return "the module drew it, but this recording predates decision logging, so why it was not dodged is not on record.";
        if (this.Blocker == DodgeBlocker.NoModule)
            return "no module was active for this fight, so there was nothing to dodge with.";
        if (!this.NeedToMove && this.ForeignPath)
            return "Minerva judged the spot safe and was not moving, but another plugin's path was running in the navmesh follower: if the character walked into this, that path walked it.";
        if (!this.NeedToMove)
            return "Minerva judged the spot safe inside its margin and lead and did not move: the AOE was larger than drawn, or resolved earlier than the cast said.";
        if (!this.Found)
            return "Minerva wanted to move and found no reachable safe cell in time.";
        return this.Blocker switch
        {
            DodgeBlocker.AutoDodgeOff => $"a safe spot {dist}y away was shown, but auto-move is off -- guidance only.",
            DodgeBlocker.MustNotMove => $"a safe spot {dist}y away was found, but a stand-still mechanic forbade moving.",
            DodgeBlocker.Hold => $"a safe spot {dist}y away was found, but a rotation's hold kept the character still for a cast.",
            DodgeBlocker.NoController => $"a safe spot {dist}y away was found, but no movement controller could walk there (hook signature or navmesh).",
            DodgeBlocker.Gaze => $"a safe spot {dist}y away was found, but Minerva held still for a gaze about to resolve; the ground cost what the gaze would have.",
            DodgeBlocker.Casting => $"a safe spot {dist}y away was found while you were hardcasting, and Minerva judged the ground not yet lethal, so it let the cast finish instead of moving.",
            DodgeBlocker.Incapacitated => $"a safe spot {dist}y away was found, but you were stunned, asleep or bound: no dodge could move you, and nothing here was a dodge failure. The mechanic to answer is whatever applied it.",
            DodgeBlocker.RunnerPath => $"a spot {dist}y away was wanted, but a duty runner was walking its own route and the ground was not yet judged lethal, so Minerva left the feet to it.",
            DodgeBlocker.Stuck => $"a spot {dist}y away was wanted, but the last walk had not moved the character, so walks for uptime were standing down: look at what is holding the feet (navmesh, another plugin).",
            // a walk for uptime or a positional goes to ground judged clear, so a hit there is a zone the module never drew
            DodgeBlocker.None when this.Steering && this.Reason == DodgeReason.Clearing
                => $"Minerva was stepping off ground that was going to fire, to a spot {dist}y away, and something landed on the way: the zone that caught you resolved sooner than the one being cleared.",
            DodgeBlocker.None when this.Steering && this.Reason is DodgeReason.Uptime or DodgeReason.Positional or DodgeReason.Positioning or DodgeReason.Travel
                => $"Minerva was walking {(this.Reason == DodgeReason.Uptime ? "back for uptime" : this.Reason == DodgeReason.Positioning ? "to a spot the module assigned" : this.Reason == DodgeReason.Travel ? "the duty's route" : "for a positional")} to a spot {dist}y away that the module considered clear, and the hit landed on the way: the module did not draw this AOE where it fell (module gap), not a late dodge.",
            DodgeBlocker.None when this.Steering && this.FollowerTaken => $"Minerva was steering to a safe spot {dist}y away, but the navmesh follower kept losing the steer between ticks: another plugin was stopping it or putting its own path in its place.",
            DodgeBlocker.None when this.Steering && this.MoverKnown && !this.MoverBusy => $"Minerva was steering to a safe spot {dist}y away but the movement layer reported nothing driving (mover: {this.Mover}), so the steer never became motion.",
            DodgeBlocker.None when this.Steering => $"Minerva was steering to a safe spot {dist}y away and did not arrive in time: more clearance lead, or the AOE resolved early.",
            _ => $"a safe spot {dist}y away was chosen but steering did not run that frame.",
        };
    }
}

/// <summary>The dodge decision as a replay op, recorded when it changes. Applying it sets
/// <see cref="WorldState.LastDodge"/> and nothing else.</summary>
public sealed class OpDodgeDecision(DodgeDecision value) : WorldState.Operation
{
    public readonly DodgeDecision Value = value;

    protected override void Exec(WorldState ws) => ws.LastDodge = this.Value with { Known = true };

    public override void Write(OperationOutput o)
    {
        var flags = (this.Value.NeedToMove ? 1u : 0u) | (this.Value.Found ? 2u : 0u) | (this.Value.Steering ? 4u : 0u)
            | (this.Value.GazeUp ? 8u : 0u) | (this.Value.Turning ? 16u : 0u) | (this.Value.Sprint ? 32u : 0u)
            | (this.Value.ForeignPath ? 64u : 0u) | (this.Value.FollowerTaken ? 128u : 0u);
        o.Tag("DODG").Emit(flags).Emit(this.Value.Target.X).Emit(this.Value.Target.Z).Emit((uint)this.Value.Reason).Emit((uint)this.Value.Blocker)
            .Emit((uint)this.Value.Mover).Emit(this.Value.MoverBusy).Emit(this.Value.UptimeTargetID, "X").Emit(this.Value.ForeignRemaining);
    }

    /// <summary>The fields from the mover on are trailing and optional, so a log written before they existed still reads.</summary>
    public static OpDodgeDecision Read(OpTokenReader r)
    {
        var flags = r.NextU32();
        var x = r.NextFloat();
        var z = r.NextFloat();
        var reason = (DodgeReason)r.NextU32();
        var blocker = (DodgeBlocker)r.NextU32();
        var mover = Mover.None;
        var busy = false;
        var moverKnown = false;
        if (r.HasMore)
        {
            mover = (Mover)r.NextU32();
            busy = r.NextBool();
            moverKnown = true;
        }
        var uptimeTarget = 0ul;
        var uptimeKnown = false;
        if (r.HasMore)
        {
            uptimeTarget = r.NextHex64();
            uptimeKnown = true;
        }
        var foreignRemaining = r.HasMore ? r.NextFloat() : 0f; // trailing and optional, as the fields before it
        return new(new DodgeDecision((flags & 1u) != 0, (flags & 2u) != 0, new WPos(x, z), reason, blocker, (flags & 4u) != 0)
        {
            GazeUp = (flags & 8u) != 0,
            Turning = (flags & 16u) != 0,
            Sprint = (flags & 32u) != 0,
            ForeignPath = (flags & 64u) != 0,
            FollowerTaken = (flags & 128u) != 0,
            ForeignRemaining = foreignRemaining,
            Mover = mover,
            MoverBusy = busy,
            UptimeTargetID = uptimeTarget,
            UptimeTargetKnown = uptimeKnown,
            MoverKnown = moverKnown,
        });
    }
}
