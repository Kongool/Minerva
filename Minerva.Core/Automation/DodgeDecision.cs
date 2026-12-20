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
    /// <summary>Standing on ground that will fire, with time still to spare: stepping off it now, while the
    /// step is short, rather than at the last second when the way out may be through another telegraph.</summary>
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
/// A walk the mover reports running but that does not move the character. Soaking Wet (Astrologian, the roommate's box),
/// 2026-10-04: 54 seconds stood at one spot while Minerva walked her for uptime, the navmesh saying the walk was under way
/// the whole time. Steering zeroes the cast budget, and Daedalus counts a running navmesh walk as moving, so she cast
/// nothing ("Holding: mechanic imminent"). After <see cref="NoProgressSeconds"/> without <see cref="ProgressYalms"/> of
/// progress, walks for uptime and positionals stand down for <see cref="StandDownSeconds"/>; danger still moves.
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

    /// <summary>Call off the stand-down just begun: the walk gets another way there (<see cref="MeshWalk.Replan"/>).
    /// Progress is still timed from now, so a way that does not move the character either stands down in turn.</summary>
    public void Resume() => this.until = default;
}

/// <summary>
/// A dodge the mover reports running but that does not move the character: there is a wall in the way, and nothing on
/// Minerva's side knows about walls outside an arena. <see cref="StuckWalk"/> stands uptime walks down and lets danger
/// move; this is the danger half. Pilgrim's Traverse floor 91, 2026-11-24: Korha ran from Invoked Dreamer's Endless
/// Nightmare (an 18y circle), stopped at 17.5y against the room's wall and stood there 1.6s with the dodge steering at a
/// point a yalm and a half behind it. Hit for 226,000, then for 263,000 by a line cast down the same spot.
/// <para>After <see cref="NoProgressSeconds"/> and <see cref="NoProgressFrames"/> frames without
/// <see cref="ProgressYalms"/> of progress the heading is blocked: a slab of ground that cannot be walked, square to the
/// heading, <see cref="SlabHalfWidth"/> to either side and <see cref="SlabDepth"/> deep, kept for
/// <see cref="BlockSeconds"/>. A wall is straight where one meets it, so the next solve looks along it or back the way
/// it came; a shallow or narrow block is stepped over to a spot that is still behind the wall. The slab begins
/// <see cref="GapYalms"/> in front of the character, which is never inside it.</para>
/// <para>Only a dodge that was moving counts: <see cref="MinWalkYalms"/> walked on it before it stopped. A character
/// that has not moved at all may be held by something this cannot see (a root, an animation, sinking sand), and
/// walling it in would trap it once it could move.</para>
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
    /// True on a frame the dodge has gone <see cref="NoProgressSeconds"/> without moving the character, whether or not
    /// that makes a block. One that never moved on this dodge may be held by the fight -- or pressed against a rock it
    /// met on an earlier walk (Grakur beside Ovni, 2026-12-20: an uptime walk left him against it, and the dodge from
    /// Concussive Oscillation steered into it for all five seconds of the cast). No block is made for that, but the
    /// navmesh can be asked for its own way out (<see cref="MeshEscape.Replan"/>).
    /// </summary>
    public bool Stalled { get; private set; }

    /// <summary>
    /// Note this frame. <paramref name="dodging"/>: a steer away from danger went out through a mover that reports it is
    /// driving, and nothing is holding the character. <paramref name="steer"/>: where that steer points. True on the
    /// frame a heading is blocked.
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
/// The last moments of a gaze, when no walk may run: a step turns the character along its walk, and no facing survives
/// that. BossmodReborn's AI stops for half a second.
/// <para>The countdown is NaN when no gaze is coming, and every comparison with NaN is false: the quest battle walk
/// asked "more than <see cref="Seconds"/> to go?", got false with no gaze anywhere, and never ran. Solo duty scripts
/// planned their route and stood still from their first commit until 2026-10-04 (The Oracle of Light, newtoon1 and
/// newtoon2). Ask this instead.</para>
/// </summary>
public static class GazeHold
{
    public const float Seconds = 0.6f;

    public static bool Holds(float secondsUntilGaze) => secondsUntilGaze <= Seconds;
}

/// <summary>
/// The last half-yalm of a walk. The followers call a point reached half a yalm short of it (Ariadne's steer stops there,
/// and our own hook did), which is harmless when the spot has a yalm of clearance and not when it is a gap thinner than
/// that. Elm Gigas, Saar 2026-10-11: sent to a cell in a 0.8y gap between two Inspirited Crosswinds arms, he stopped
/// 0.5y short of it, 0.1y inside one arm, and stood there for 3.8 seconds with the dodge asking for a move the follower
/// would not make; the arm hit him. While that close the steer is aimed a yalm on through the point, so the follower
/// keeps walking, until the character is within <see cref="Reached"/> of it.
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

/// <summary>Which mover a steer went through. Mirrors the plugin's movement controller so a log can say
/// whether a steer had anything under it.</summary>
public enum Mover : byte
{
    None = 0,
    /// <summary>The raw input override.</summary>
    Hook = 1,
    /// <summary>The navmesh plugin steering straight at a point.</summary>
    NavSteer = 2,
    /// <summary>The navmesh plugin walking a handed-over path.</summary>
    NavPath = 3,
    /// <summary>The navmesh plugin walking a route with heights: a quest battle's, or the mesh's way round a wall
    /// (<see cref="MeshWalk"/>).</summary>
    NavTravel = 4,
}

/// <summary>
/// When a dodge needs Sprint: the way out is longer than walking covers before the ground under the character fires.
/// Eale's Arresting Gaze, 2026-10-03: Rosa's way out of the cone was 18.4y with 2.9s left, walking covers 17.4y, and she
/// was paralysed a yalm and a half short. Sprint (+30%) covers about 22y. She did sprint -- half a second before the hit.
/// </summary>
public static class DodgeSprint
{
    /// <summary>Ask once the walk needs more than this share of the time left: a walk that just fits has no room for a
    /// late start, a bend in the route or a cast it waits on.</summary>
    public const float Slack = 0.85f;

    /// <summary>Only for ground firing within this many seconds; further off, walking still has time to work.</summary>
    public const float Horizon = 6f;

    public static bool Wanted(float escapeDistance, float secondsLeft, float moveSpeed)
        => secondsLeft > 0f && secondsLeft <= Horizon && escapeDistance > secondsLeft * moveSpeed * Slack;

    /// <summary>How long an ask stands once made, while the dodge is still under way.</summary>
    public const double HoldSeconds = 2d;

    /// <summary>
    /// Whether to ask this frame. <see cref="Wanted"/> is a threshold the walk itself crosses back over: a step later the
    /// way out is a step shorter and the ask is gone, so it stood for one frame, and a caster mid-cast or a GCD's
    /// animation lock let that frame pass. Daedalus pressed Sprint for it twice in a day of asks (2026-10-04). Once
    /// asked, it holds for <see cref="HoldSeconds"/> while the dodge is under way, and lets go as soon as it is not.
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
/// Whose route the navmesh follower is walking. Ariadne has one follower and no notion of an owner: a steer or a path
/// from anyone replaces whatever it held, and <c>ariadne.PathIsRunning</c> stays up either way. Holminster Switch,
/// 2026-10-02: Theseus sent a wall-to-wall walk to the next pack, Minerva's uptime steer replaced it every tick, and the
/// tank stood on the first pack for 22 seconds while Theseus believed its walk was under way.
/// </summary>
public static class FollowerOwnership
{
    /// <summary>
    /// Does the follower still hold what Minerva last gave it? <paramref name="followerSteering"/> and
    /// <paramref name="followerWaypoints"/> are what the backend reports, null where it cannot say (vnavmesh has no
    /// steer); then the answer is the old one, "ours if we issued something".
    /// <list type="bullet">
    /// <item>A steer is ours while the follower is steering: nobody else uses Ariadne's SteerTo.</item>
    /// <item>A path is ours while the follower is not steering and holds no more waypoints than we handed it: a follower
    /// only ever consumes them, so more means someone else's path replaced ours.</item>
    /// </list>
    /// <para>The count alone cannot tell a path of the same size or smaller from ours. Saar, Eureka Pyros 2026-12-07
    /// (Flauros): two corners handed over to walk out of Wild Charge, replaced by Charon's two-waypoint walk to the
    /// party leader; counted as ours, never handed over again, and the leader's walk took Saar back across the lane
    /// twice. So where the follower says how far its path still runs (<paramref name="followerRemaining"/>, Ariadne's
    /// <c>Path.RemainingDistance</c>), that must be the length left on ours (<paramref name="ownRemaining"/>, from
    /// <see cref="Remaining"/>) to within <see cref="RemainingSlackYalms"/>.</para>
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

    /// <summary>Both lengths are measured from the same position in the same frame, so they agree to rounding; the
    /// slack is for a follower that drops a waypoint between the two questions.</summary>
    public const float RemainingSlackYalms = 0.75f;

    /// <summary>
    /// The length left on the path Minerva handed over, measured as the follower measures its own: from the character
    /// to the first waypoint still held, then along the rest. <paramref name="held"/> is how many waypoints the
    /// follower reports; it only ever consumes them from the front. Null when that says nothing (none held, or more
    /// than were handed over).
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
/// What the dodge decided at one moment of a fight, in the shape a person asks about afterwards: did it
/// want to move, to where, why, and what stopped it. Recorded into the replay beside the world (see
/// <see cref="OpDodgeDecision"/>) so a hit taken can be explained from the log rather than from memory.
/// </summary>
public readonly record struct DodgeDecision(bool NeedToMove, bool Found, WPos Target, DodgeReason Reason, DodgeBlocker Blocker, bool Steering)
{
    /// <summary>True once a recorded decision has been applied; the default is "nothing known yet".</summary>
    public bool Known { get; init; }

    /// <summary>The escape is longer than walking covers in the time left, so Minerva asked for Sprint
    /// (<see cref="DodgeSprint"/>, published as <c>Minerva.Hints.WantSprint</c>).</summary>
    public bool Sprint { get; init; }

    /// <summary>A gaze was up: the hints carried forbidden directions this frame.</summary>
    public bool GazeUp { get; init; }

    /// <summary>Minerva issued a facing this frame (Face is on and a safe heading existed).</summary>
    public bool Turning { get; init; }

    /// <summary>Which mover the steer went through.</summary>
    public Mover Mover { get; init; }

    /// <summary>The mover reported it was actually driving. A steer with this false never became motion.</summary>
    public bool MoverBusy { get; init; }

    /// <summary>The mover fields were recorded (logs before 2026-09-05 evening have none).</summary>
    public bool MoverKnown { get; init; }

    /// <summary>The enemy the walk back to uptime was aimed at this frame (0 = none). This is what tells a replay
    /// whether the character was being walked to the add or back to the boss.</summary>
    public ulong UptimeTargetID { get; init; }

    /// <summary>The uptime target was recorded (logs before recorder revision 3 have none).</summary>
    public bool UptimeTargetKnown { get; init; }

    /// <summary>
    /// The navmesh follower was walking a path Minerva did not hand it: another plugin had the feet. Recorded so a
    /// walk the dodge never ordered can be put down to the follower or ruled out (Korha, Provenance Watcher
    /// 2026-12-12: 21y into a cone while the decision read "no need to move", and nothing on record said who drove).
    /// </summary>
    public bool ForeignPath { get; init; }

    /// <summary>Yalms that path had left when it was first seen; 0 when the follower could not say. Held for as
    /// long as the path runs, so it does not write a line a frame.</summary>
    public float ForeignRemaining { get; init; }

    /// <summary>
    /// The steer Minerva handed the follower last tick was gone when this tick came to renew it, with the character
    /// not yet there: something stopped it or put a path in its place between two ticks. <see cref="MoverBusy"/>
    /// cannot show this, being read just after the steer is renewed. Held a second so it does not flicker.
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

    /// <summary>
    /// The answer to "why did I eat that", given whether the module had drawn anything for the hit and how
    /// far the chosen spot was. Each branch names the one thing to change.
    /// </summary>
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
            // walking for uptime or a positional means the destination was judged clear, so a hit there is a zone
            // the module never drew (Web of Terror, 2026-09-05: back toward the boss into an undrawn funnel lane)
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

/// <summary>
/// The dodge decision as a replay op: recorded when it changes, so the log carries what Minerva chose
/// beside what the world did. Applying it sets <see cref="WorldState.LastDodge"/> and nothing else.
/// </summary>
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

    /// <summary>The parser's half of <see cref="Write"/>. The mover fields are trailing and optional, so
    /// a log written before they existed still reads.</summary>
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
