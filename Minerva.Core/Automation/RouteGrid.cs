namespace Minerva;

/// <summary>
/// A walkable-cost map of the arena, built once per solve, answering "what does it actually cost to get
/// there" instead of "how far away is it in a straight line".
/// <para>Straight-line distance is a fine tiebreak on open ground and a lie anywhere else. Told to hide
/// behind a boulder, a nearest-cell solver picks the safe wedge with the smallest euclidean distance and
/// steers at it — through the boulder casting the wedge, because nothing in the scoring knows the rock is
/// there. Costing a route rather than a displacement is what makes "go round it" expressible at all.</para>
/// <para>Obstacles are impassable; imminent danger is passable at a penalty, because it usually has to be.
/// Line-of-sight mechanics forbid everything except a few shadows, so reaching the next shadow across open
/// ground is normal and correct — but only when there is no safer way round.</para>
/// </summary>
public sealed class RouteGrid
{
    /// <summary>What a step through ground that is about to become lethal costs, against 1 for safe ground.
    /// High enough to go the long way when one exists, finite so that crossing is still possible.</summary>
    public const float DangerStepPenalty = 6f;

    /// <summary>
    /// What a step costs through ground that will have fired before the character can get across it.
    /// Crossing a telegraph is a normal thing to do -- it fires in four seconds and the walk takes one --
    /// and <see cref="DangerStepPenalty"/> prices that. Crossing one that fires while you are still in it
    /// is not a detour, it is the hit: Pallmagia, 2026-09-06, the escape from a 30-yalm circle ran straight
    /// through a cone with 0.7s left on it, because six yalms of penalty was cheaper than going round.
    /// </summary>
    public const float LethalStepPenalty = 1000f;

    /// <summary>
    /// <see cref="LethalStepPenalty"/> once for every zone over the cell. A cell under two things that will both
    /// hit is worse than a cell under one. Priced flat, they were equal: escaping a breath cone that fires
    /// before the walk ends makes every cell of the escape lethal, and cutting through a standing haze inside
    /// that cone then cost nothing extra (Claret Dragon, 2026-09-14).
    /// <para>Ground already live counts once however many such zones overlap, and only half where the cell is in its
    /// safety-margin ring rather than inside it. Wyvern Piece, 2026-10-22: Korha twice took Burns -- a damage over
    /// time she could not heal through -- crossing a Liquid Hell pool 1.6-2.2y from its centre. Every live zone over
    /// the cell counted in full, the margin ring included, so the rim of a pool cost what its middle did and two pools
    /// meeting cost double, and a forced crossing went through the middle of one pool rather than where they meet.</para>
    /// </summary>
    private float LethalPenalty(int c)
    {
        if (this.insideLive == null)
            return LethalStepPenalty * Math.Max(1, System.Numerics.BitOperations.PopCount(this.zones[c]));
        var telegraphs = System.Numerics.BitOperations.PopCount(this.zones[c] & this.pending);
        var live = this.insideLive[c] ? 1f : (this.zones[c] & ~this.pending) != 0 ? LiveMarginShare : 0f;
        return MathF.Max(DangerStepPenalty, LethalStepPenalty * (telegraphs + live));
    }

    /// <summary>What a step in the margin ring of ground already live counts for, against one inside it.</summary>
    private const float LiveMarginShare = 0.5f;

    /// <summary>How much dearer a step that walks into a hit is than any other lethal step (see <see cref="Flood"/>).</summary>
    private const float HitMultiplier = 10f;

    /// <summary>Slack on the arrival estimate, in seconds: the route is a grid path and the character
    /// accelerates, so a cell is only counted as crossed in time with a little room to spare.</summary>
    private const float ArrivalSlack = 0.3f;

    private const float Diagonal = 1.41421356f;

    /// <summary>How far outside the arena, in yalms, the grid still reaches for a character standing there. Further
    /// out is someone arriving, not someone who stepped over the edge, and routing them would mean a huge grid.</summary>
    private const float MaxOutsideReach = 10f;

    private readonly WPos origin;   // world position of cell (0,0)
    private readonly float cell;
    private readonly int w, h;
    private readonly bool[] blocked;
    private readonly bool[] outside;  // out of bounds: blocked, but walkable back in by a character who is already out
    private readonly byte[]? brokenSteps;   // steps between two floor cells that cross off the floor (ArenaBounds.BrokenSteps)
    private readonly bool[] solid;    // inside an obstacle: blocked, always
    private readonly bool[] risky;
    private readonly float[] dangerIn;  // seconds until each cell is lethal; MaxValue when it never is
    private readonly ulong[] zones;     // which zones make each risky cell risky, as AIHints.ImminentZonesAt
    private readonly float speed;
    private readonly float[] cost;    // penalised: what decides which way to go
    private readonly float[] length;  // plain yalms along that route: what the destination is scored on
    private readonly int[] came;
    private readonly bool[] intoHit;  // the route here steps into something new that fires before it is crossed
    private readonly bool[] intoLate; // ... or into one that does only by the solve's clock: late by the clearance lead
    private readonly ulong pending;   // zones that have not fired yet: telegraphs, as against ground already live
    private readonly bool[]? insideLive;  // inside ground already live, margin not counted; null with more than 64 zones
    private readonly float[] firesIn = new float[64];  // seconds by the real clock until each zone fires (bit 63: the soonest of the rest)
    private readonly AIHints hints;

    // what it was built for, so a solve can hand the same grid to every attempt asking the same question
    private readonly ArenaBounds builtBounds;
    private readonly int builtObstacles;
    private readonly DateTime builtDeadline, builtNow, builtLiveBy;
    private readonly WPos builtPlayer;
    private readonly float builtMargin;
    private readonly float floodLimit;

    public int Width => this.w;
    public int Height => this.h;

    public RouteGrid(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin)
        : this(hints, deadline, player, cellSize, margin, deadline, 0f)
    {
    }

    /// <param name="now">When the solve is happening, so a cell's danger can be compared with the time it
    /// takes to walk there.</param>
    /// <param name="moveSpeed">Yalms per second; zero disables the arrival check entirely.</param>
    /// <param name="liveBy">The real time now. <paramref name="now"/> is the solve's, which a clearance lead moves ahead
    /// of the clock; a zone that goes off by this is live ground rather than a telegraph still to fire (see
    /// <see cref="WalksIntoAHit"/>). Defaults to <paramref name="now"/>.</param>
    /// <param name="floodLimit">How far from the player, in yalms along the route, the search goes on; ground past it
    /// is unreachable to this grid. The search is nearly all of what a grid costs and it covers the whole floor: on the
    /// 51y floor of an open-field boss 7ms a grid, three to five grids a solve, a solve every frame the toon is in danger
    /// (Provenance Watcher, 2026-12-12: 27-40ms a frame on Miso'rry's client, frames of 46ms turned to 95ms).</param>
    public RouteGrid(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, DateTime now, float moveSpeed, DateTime liveBy = default, float floodLimit = float.MaxValue)
    {
        this.floodLimit = floodLimit;
        this.cell = cellSize;
        this.speed = moveSpeed;
        this.hints = hints;
        this.builtBounds = hints.Bounds;
        this.builtObstacles = hints.TemporaryObstacles.Count;
        this.builtDeadline = deadline;
        this.builtNow = now;
        this.builtLiveBy = liveBy;
        this.builtPlayer = player;
        this.builtMargin = margin;
        var clock = liveBy == default ? now : liveBy;
        Array.Fill(this.firesIn, float.MaxValue);
        for (var k = 0; k < hints.ForbiddenZones.Count; ++k)
        {
            var a = hints.ForbiddenZones[k].Activation;
            var bit = Math.Min(k, 63);
            this.firesIn[bit] = MathF.Min(this.firesIn[bit], a == default ? 0f : (float)(a - clock).TotalSeconds);
        }
        var center = hints.Center;
        // wide enough to hold a character who is a little way outside the arena, so there is a route back in
        var reach = MathF.Max(hints.Bounds.Extent, MathF.Min((player - center).Length() + cellSize, hints.Bounds.Extent + MaxOutsideReach));
        this.origin = new WPos(center.X - reach, center.Z - reach);
        this.w = Math.Max(1, (int)MathF.Ceiling((reach * 2f) / cellSize) + 1);
        this.h = this.w;

        var n = this.w * this.h;
        this.blocked = new bool[n];
        this.outside = new bool[n];
        this.solid = new bool[n];
        this.risky = new bool[n];
        this.dangerIn = new float[n];
        this.zones = new ulong[n];
        this.cost = new float[n];
        this.length = new float[n];
        this.came = new int[n];
        this.intoHit = new bool[n];
        this.intoLate = new bool[n];
        for (var k = 0; k < hints.ForbiddenZones.Count; ++k)
        {
            if (hints.ForbiddenZones[k].Activation > (liveBy == default ? now : liveBy))
                this.pending |= 1ul << Math.Min(k, 63);
        }

        // The arena does not change between rungs or between frames, so the floor is rasterised once per
        // shape and kept on the bounds itself, the way BossmodReborn keeps its pathfinding map. It was
        // costing a full pass of point-in-polygon over the grid on each of the four grids a solve builds.
        hints.Bounds.CopyOutsideMask(center, this.origin, this.cell, this.w, this.h, this.outside);
        this.brokenSteps = hints.Bounds.BrokenSteps;   // for the grid just asked about; kept by reference, never written

        // Which zones touch which cell is the same for every grid of a solve; only the deadline differs. Measured
        // once and shared (see AIHints.ZoneTouches) -- it was most of the cost of a solve with many zones up.
        var touches = hints.ZoneTouches(this.origin, this.cell, this.w, this.h, margin);

        // Which cells are inside ground already live, the margin not counted: what a step into it is priced on
        // (LethalPenalty).
        var inside = touches != null ? hints.ZoneTouches(this.origin, this.cell, this.w, this.h, 0f) : null;
        if (inside != null)
        {
            this.insideLive = new bool[n];
            var live = ~this.pending;
            for (var k = 0; k < n; ++k)
                this.insideLive[k] = (inside[k] & live) != 0;
        }

        for (var z = 0; z < this.h; ++z)
        {
            for (var x = 0; x < this.w; ++x)
            {
                var i = (z * this.w) + x;
                var p = this.Center(x, z);
                this.cost[i] = float.MaxValue;
                this.length[i] = float.MaxValue;
                this.came[i] = -1;

                // out of bounds and inside something solid are both "cannot be here"; danger is not
                this.solid[i] = hints.InObstacle(p);
                this.blocked[i] = this.outside[i] || this.solid[i];
                this.dangerIn[i] = float.MaxValue;
                if (!this.solid[i])   // outside cells too: the way back in from outside the arena is priced like any other ground
                {
                    // One pass over the zones for all three answers; see AIHints.DangerAt.
                    var danger = touches != null ? hints.DangerFromTouches(touches[i], deadline, now) : hints.DangerAt(p, deadline, now, margin);
                    this.risky[i] = danger.Risky;
                    if (danger.Risky)
                    {
                        this.zones[i] = danger.Zones;
                        if (this.speed > 0f)
                            this.dangerIn[i] = danger.SecondsUntilDanger;
                    }
                }
            }
        }

        this.Flood(player);
    }

    public WPos Center(int x, int z) => new(this.origin.X + (x * this.cell), this.origin.Z + (z * this.cell));

    /// <summary>Would a grid built now with these arguments be this one? Within one solve only the floor (a retry on the
    /// spare bounds) and the obstacles could have changed besides the arguments themselves.</summary>
    internal bool BuiltFor(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, DateTime now, float moveSpeed, DateTime liveBy, float floodLimit = float.MaxValue)
        => this.floodLimit == floodLimit && ReferenceEquals(this.hints, hints) && ReferenceEquals(this.builtBounds, hints.Bounds) && this.builtObstacles == hints.TemporaryObstacles.Count
            && this.builtDeadline == deadline && this.builtPlayer == player && this.cell == cellSize && this.builtMargin == margin
            && this.builtNow == now && this.speed == moveSpeed && this.builtLiveBy == liveBy;

    /// <summary>For each cell outside the floor, how many steps it is from the nearest cell that is not; zero for
    /// those. A breadth-first flood inward from the floor's own edge.</summary>
    private int[] OutsideDepth()
    {
        var n = this.w * this.h;
        var depth = new int[n];
        var queue = new Queue<int>();
        for (var k = 0; k < n; ++k)
        {
            if (this.outside[k])
            {
                depth[k] = int.MaxValue;
            }
            else
            {
                queue.Enqueue(k);
            }
        }

        while (queue.TryDequeue(out var k))
        {
            var kx = k % this.w;
            var kz = k / this.w;
            for (var dz = -1; dz <= 1; ++dz)
            {
                for (var dx = -1; dx <= 1; ++dx)
                {
                    var nx = kx + dx;
                    var nz = kz + dz;
                    if (nx < 0 || nx >= this.w || nz < 0 || nz >= this.h)
                        continue;
                    var j = (nz * this.w) + nx;
                    if (depth[j] != int.MaxValue)
                        continue;
                    depth[j] = depth[k] + 1;
                    queue.Enqueue(j);
                }
            }
        }

        return depth;
    }

    /// <summary>The zones of <paramref name="zoneMask"/> that fire within <paramref name="seconds"/> by the real clock. Not
    /// <see cref="dangerIn"/> plus the lead: that is clamped at the solve's now, so a zone firing inside the lead would read
    /// as firing a whole lead away (Abductor, replayed 2026-10-24: a walk through an Aerosnare cone 0.16s from firing).</summary>
    private ulong FiringBy(ulong zoneMask, float seconds)
    {
        var firing = 0ul;
        for (var bits = zoneMask; bits != 0; bits &= bits - 1)
        {
            var k = System.Numerics.BitOperations.TrailingZeroCount(bits);
            if (this.firesIn[k] <= seconds)
                firing |= 1ul << k;
        }
        return firing;
    }

    /// <summary>Is the cell's centre inside one of these zones proper, not merely within the margin of it?</summary>
    private bool InsideAny(int cell, ulong zoneMask)
    {
        if (zoneMask == 0)
            return false;
        var p = this.Center(cell % this.w, cell / this.w);
        for (var k = 0; k < Math.Min(this.hints.ForbiddenZones.Count, 63); ++k)
        {
            if ((zoneMask & (1ul << k)) != 0 && this.hints.ForbiddenZones[k].Contains(p))
                return true;
        }
        return false;
    }

    public bool TryCellOf(WPos p, out int x, out int z)
    {
        x = (int)MathF.Round((p.X - this.origin.X) / this.cell);
        z = (int)MathF.Round((p.Z - this.origin.Z) / this.cell);
        return x >= 0 && x < this.w && z >= 0 && z < this.h;
    }

    public bool Blocked(int x, int z) => this.blocked[(z * this.w) + x];

    /// <summary>
    /// Does the route to this cell walk into a telegraph that fires before the character is across it -- one it
    /// is not already standing in? Leaving a zone about to go off means crossing it, and that is the escape;
    /// stepping into a different one on the way is the hit. Ground already live (a puddle, a hazard that is
    /// already out) does not count: that is priced by the route, not refused. See <see cref="Flood"/>.
    /// <para>By the real clock. A route that is late only by the clearance lead answers <see cref="LateByTheLead"/>.</para>
    /// </summary>
    public bool WalksIntoAHit(int x, int z) => this.intoHit[(z * this.w) + x];

    /// <summary>Does the route to this cell step into a telegraph it is across in real time, but not by the lead's clock?
    /// Ground for a dodge to take only when nothing reachable is clear by the lead (see ArenaPathfinder.TryNearestSafe).</summary>
    public bool LateByTheLead(int x, int z) => this.intoLate[(z * this.w) + x];

    /// <summary>
    /// Is this cell off the arena floor?
    ///
    /// <para>Distinct from <see cref="Blocked"/> on purpose. The cell the character is standing on is
    /// force-unblocked below so the flood has somewhere to start -- otherwise a character knocked outside
    /// could not be routed anywhere at all. That makes it walkable, not standable: without this the search
    /// happily answers "the nearest safe cell is the one you are on" and the dodge leaves someone stranded
    /// off the floor, which is what it did.</para>
    /// </summary>
    public bool Outside(int x, int z) => this.outside[(z * this.w) + x];

    public bool Risky(int x, int z) => this.risky[(z * this.w) + x];

    /// <summary>
    /// How far the character actually walks to reach this cell, in yalms. Infinity when it cannot.
    /// <para>The route length, not the penalised cost. The penalty exists to choose between routes; letting
    /// it into the destination score would make a cell that happens to sit past a telegraph look several
    /// times further away than it is, and every weight tuned against plain distance — goal zones, uptime,
    /// positionals — would be swamped by it.</para>
    /// </summary>
    public float CostAt(int x, int z)
    {
        var c = this.length[(z * this.w) + x];
        return c == float.MaxValue ? float.PositiveInfinity : c;
    }

    /// <summary>
    /// The whole route to <paramref name="target"/>, player-exclusive, with every redundant point removed.
    ///
    /// <para>A navmesh follower is handed a path and walks it, so it wants the whole thing: give it one point and it walks the straight chord to that point, straight through whatever
    /// the route was bending around. That is not the follower's fault -- it was told to go there.</para>
    ///
    /// <para>String-pulled: from each kept point, skip ahead to the furthest one still reachable in a straight
    /// line. What survives is the corners. The first corner is also where a mover we steer ourselves aims.</para>
    /// </summary>
    public List<WPos> Route(WPos player, WPos target)
    {
        if (!this.TryCellOf(target, out var tx, out var tz) || this.CostAt(tx, tz) == float.PositiveInfinity)
            return [target];

        // came[] runs destination -> player, so this is reversed to walk the other way
        var back = new List<int>();
        var i = (tz * this.w) + tx;
        while (i >= 0 && back.Count <= this.w * this.h)
        {
            back.Add(i);
            i = this.came[i];
        }
        back.Reverse();

        var route = new List<WPos>();
        var from = player;
        var fromCost = 0f;
        var fromLength = 0f;
        var at = 0;
        var crossed = new ulong[back.Count];
        while (at < back.Count)
        {
            // the zones the path itself passes through from the point we stand on to each cell ahead
            var sofar = at > 0 ? this.zones[back[at - 1]] : 0ul;
            for (var j = at; j < back.Count; ++j)
                crossed[j] = sofar |= this.zones[back[j]];

            var furthest = -1;
            for (var j = back.Count - 1; j >= at; --j)
            {
                if (this.Shortcut(from, fromCost, fromLength, back[j], crossed[j]) && this.StaysOnFloor(from, back[j]))
                {
                    furthest = j;
                    break;
                }
            }
            var keep = furthest < 0 ? at : furthest;   // nothing ahead is a fair shortcut: keep the next cell
            var cellIndex = back[keep];
            from = this.Center(cellIndex % this.w, cellIndex / this.w);
            fromCost = this.cost[cellIndex];
            fromLength = this.length[cellIndex];
            route.Add(from);
            at = keep + 1;
        }

        if (route.Count == 0 || !route[^1].AlmostEqual(target, 0.01f))
            route.Add(target);
        return route;
    }

    /// <summary>
    /// May the route jump straight from <paramref name="from"/> to the path cell <paramref name="toIndex"/>?
    /// Only if nothing solid is in the way and the straight line costs no more, at the prices the search used,
    /// than the stretch of path it replaces.
    /// <para>The simplifier used to ask about walls alone. Danger is not a wall -- it is priced, so the search
    /// can still cross it when that is the only way -- and so a path that went carefully round a standing
    /// puddle was handed on as one straight step through it. Cursed Resurgence, 2026-09-13: twice in one pull,
    /// 2.3 and 4.9 yalms deep. On clean ground the straight line is always the cheaper, so routes shorten
    /// exactly as before; through danger it is not, so the detour survives.</para>
    /// <para>Price alone is not enough while escaping ground that fires before the walk ends: then every yalm of
    /// the path is lethal, and a line trading that ground for a puddle's costs the same. Claret Dragon,
    /// 2026-09-14, out of a breath cone and 1-2 yalms through a standing haze. So the line may also cross only
    /// danger the stretch it replaces crosses too (<paramref name="crossed"/>).</para>
    /// </summary>
    private bool Shortcut(WPos from, float fromCost, float fromLength, int toIndex, ulong crossed)
    {
        var to = this.Center(toIndex % this.w, toIndex / this.w);
        if (!this.Walkable(from, to))
            return false;

        var d = to - from;
        var len = d.Length();
        var steps = Math.Max(1, (int)MathF.Ceiling(len / MathF.Max(this.cell * 0.5f, 0.1f)));
        var sub = len / steps;
        var straight = 0f;
        var dearest = 1f;
        for (var s = 1; s <= steps; ++s)
        {
            var p = from + (d * ((float)s / steps));
            if (!this.TryCellOf(p, out var x, out var z))
                return false;
            var c = (z * this.w) + x;
            var penalty = 1f;
            if (this.risky[c])
            {
                if ((this.zones[c] & ~crossed) != 0)
                    return false;
                penalty = DangerStepPenalty;
                if (this.speed > 0f && this.dangerIn[c] <= ((fromLength + (sub * s)) / this.speed) + ArrivalSlack)
                    penalty = this.LethalPenalty(c);
            }
            straight += sub * penalty;
            dearest = MathF.Max(dearest, penalty);
        }

        // One cell of slack at the dearest price the line pays. Sampling a line and stepping a grid disagree by
        // about a cell, and on lethal ground a cell is a thousand yalms of cost: without this, escaping the
        // ground underfoot (where the path and the line cross the same danger) was chopped into cell-sized
        // steps. A real crossing of a puddle is many cells deep and still loses.
        return straight <= (this.cost[toIndex] - fromCost) + (this.cell * dearest);
    }

    /// <summary>Does the straight line from <paramref name="from"/> to the path cell <paramref name="toIndex"/> stay on the
    /// floor itself? The grid knows the floor only at cell centres, so a line it finds walkable can still clip a corner of
    /// the floor by up to half a cell. Lauda, 2026-11-05 10:35: a leg cut 0.09y into the corner of a notch whose edge is
    /// fire, and Korha took Burns there. A route kept from frame to frame is held to the same test
    /// (<see cref="ArenaPathfinder.RouteStaysOnFloor"/>), which such a leg failed.</summary>
    private bool StaysOnFloor(WPos from, int toIndex)
        => ArenaPathfinder.RouteStaysOnFloor(this.hints, from, [this.Center(toIndex % this.w, toIndex / this.w)]);

    /// <summary>Is the straight line between these two points clear of anything solid?</summary>
    public bool Walkable(WPos from, WPos to)
    {
        var d = to - from;
        var len = d.Length();
        var steps = (int)MathF.Ceiling(len / MathF.Max(this.cell * 0.5f, 0.1f));
        for (var s = 1; s <= steps; ++s)
        {
            var p = from + (d * ((float)s / steps));
            if (!this.TryCellOf(p, out var x, out var z) || this.blocked[(z * this.w) + x])
                return false;
        }

        return true;
    }

    /// <summary>
    /// Dijkstra outward from the player. A plain queue is not enough — a step into danger costs several
    /// times a step across clear ground, so cells do not settle in the order they are reached.
    /// </summary>
    private void Flood(WPos player)
    {
        if (!this.TryCellOf(player, out var px, out var pz))
            return;

        // standing inside something solid is recoverable: treat the cell we occupy as passable, or the
        // whole solve returns nothing and the character freezes exactly when it most needs to move
        var start = (pz * this.w) + px;
        this.blocked[start] = false;
        this.cost[start] = 0f;
        this.length[start] = 0f;
        var startZones = this.zones[start];   // what the character is standing in: leaving it is not a new hit

        // ... and what it is only standing beside. A cell holds every zone within the safety margin of it, so a
        // character a step outside a telegraph has that telegraph among its own, and walking the whole width of it was
        // "leaving". Elm Gigas, 2026-10-11: Korha stood 0.8y clear of an Ancient Aero line due in a second when another
        // landed on him, due in three; the way out of the second ran straight across the first, and he was in the
        // middle of it when it fired. Beside one, stepping into it is the hit, the same as for any other.
        var beside = 0ul;
        for (var k = 0; k < Math.Min(this.hints.ForbiddenZones.Count, 63); ++k)
        {
            var bit = 1ul << k;
            if ((startZones & this.pending & bit) != 0 && !this.hints.ForbiddenZones[k].Contains(player))
                beside |= bit;
        }

        // From outside the floor, outside ground is the way back in and nothing else: each step through it must be
        // nearer the floor than the last. Priced like floor and walkable in any direction, it was also a way AROUND:
        // Appalling Behavior, 2026-09-26, Saar stood 0.8y past the 18y floor with a circle about to fire between him and
        // the safe spot, and the cheapest route ran along the outside at 19-20.5y -- the barrier's ring -- and he
        // followed it into the barrier.
        var depth = this.outside[start] ? this.OutsideDepth() : null;

        var open = new PriorityQueue<int, float>();
        open.Enqueue(start, 0f);
        var settled = new bool[this.w * this.h];

        while (open.TryDequeue(out var i, out _))
        {
            if (settled[i])
                continue;
            settled[i] = true;
            if (this.length[i] > this.floodLimit)
                continue;   // reached, and priced; nothing is looked for beyond it

            var cx = i % this.w;
            var cz = i / this.w;
            var baseCost = this.cost[i];

            for (var dz = -1; dz <= 1; ++dz)
            {
                for (var dx = -1; dx <= 1; ++dx)
                {
                    if (dx == 0 && dz == 0)
                        continue;
                    var nx = cx + dx;
                    var nz = cz + dz;
                    if (nx < 0 || nx >= this.w || nz < 0 || nz >= this.h)
                        continue;
                    var j = (nz * this.w) + nx;
                    if (settled[j])
                        continue;

                    // A character already outside the arena has to cross outside ground to get back in: from the start
                    // or another outside cell, an outside cell is walkable. Once inside, nothing leads back out. Lost on
                    // the Wind, 2026-09-14: 1.8 yalms into the death wall, every neighbour was out of bounds, nothing
                    // inside was reachable, and the dodge stood still in the wall.
                    var escaping = (i == start || this.outside[i]) && this.outside[j] && !this.solid[j]
                        && depth != null && depth[j] < depth[i];
                    if (this.blocked[j] && !escaping)
                        continue;

                    // two floor cells with the floor's edge between them (ArenaBounds.BrokenSteps): not a step
                    if (this.brokenSteps != null && !this.outside[i] && !this.outside[j] && (this.brokenSteps[i] & ArenaBounds.StepBit(dx, dz)) != 0)
                        continue;

                    // no cutting a diagonal between two solid cells -- that is a corner, not a gap. Off the floor, only a
                    // real wall is a corner: a step from outside ground back onto the floor between two outside cells is
                    // the way in. Tiny Terror, 2026-10-03: Xia stood 0.6y past the 18y floor on a cell touching it only
                    // diagonally; both straight neighbours were outside and no nearer, the diagonal was refused as a
                    // corner, nothing was reachable, and the dodge said "no safe spot" for 30 seconds while two AOEs
                    // landed on her.
                    var cornerA = (cz * this.w) + nx;
                    var cornerB = (nz * this.w) + cx;
                    var offFloor = escaping || ((i == start || this.outside[i]) && !this.outside[j]);
                    if (dx != 0 && dz != 0 && (offFloor ? this.solid[cornerA] || this.solid[cornerB] : this.blocked[cornerA] || this.blocked[cornerB]))
                        continue;

                    var step = (dx != 0 && dz != 0 ? Diagonal : 1f) * this.cell;
                    var penalty = 1f;
                    var hit = false;
                    var lateByLead = false;
                    if (this.risky[j])
                    {
                        // Would it still be safe to be in that cell when we got there? The route so far is
                        // this.length[i] yalms, so arrival is that plus this step, divided by walk speed.
                        penalty = DangerStepPenalty;
                        var arriving = ((this.length[i] + step) / this.speed) + ArrivalSlack;
                        if (this.speed > 0f && this.dangerIn[j] <= arriving)
                        {
                            penalty = this.LethalPenalty(j);
                            // only a telegraph that has not gone off yet: a puddle or an orbiting hazard that is already
                            // live is ground to cross at a price, and stepping over one to escape something worse is
                            // often the right call (Elm Gigas' capsules, 2026-09-26, held a character inside a cyclone)
                            // -- and only one it fires on by the real clock. A step that is late only by the clearance
                            // lead is lethal ground at its usual price, not the hit. Wyvern Piece, 2026-10-24: the way
                            // round a Liquid Hell pool ran through a Buffet line's band and left it 2.1s before the line
                            // fired; under Korha's 1.7s lead its last cells counted as walking into it, at ten times a
                            // step of pool, and the route went through the middle of the pool and gave her the Burns
                            // that killed her.
                            var late = this.FiringBy(this.zones[j] & this.pending, arriving);
                            hit = (late & ~startZones) != 0 || this.InsideAny(j, late & beside);
                            lateByLead = !hit && ((this.zones[j] & ~startZones & this.pending) != 0 || this.InsideAny(j, this.zones[j] & beside));
                            // A route that walks into a hit is no route at all to the search that picks a destination
                            // (WalksIntoAHit refuses it), so one that crosses live ground instead must win whenever there
                            // is one. Priced alike, a detour through the edge of a Buffet line that fired before it was
                            // across beat a yalm of Liquid Hell, the destination was refused, and the dodge held in
                            // Blazing Trail (Wyvern Piece, 2026-10-22).
                            if (hit)
                                penalty *= HitMultiplier;
                        }
                    }
                    var next = baseCost + (step * penalty);
                    if (next >= this.cost[j])
                        continue;
                    this.cost[j] = next;
                    this.length[j] = this.length[i] + step;
                    this.came[j] = i;
                    this.intoHit[j] = this.intoHit[i] || hit;
                    this.intoLate[j] = this.intoLate[i] || lateByLead;
                    open.Enqueue(j, next);
                }
            }
        }
    }
}
