namespace Minerva;

/// <summary>
/// A walkable-cost map of the arena, built once per solve: what it costs to get somewhere, not how far it is in a
/// straight line. Obstacles are impassable; imminent danger is passable at a penalty, since reaching the next
/// shadow of a line-of-sight mechanic means crossing it.
/// </summary>
public sealed class RouteGrid
{
    /// <summary>What a step through ground that is about to become lethal costs, against 1 for safe ground.
    /// High enough to go the long way when one exists, finite so that crossing is still possible.</summary>
    public const float DangerStepPenalty = 6f;

    /// <summary>What a step costs through ground that will have fired before the character is across it: that is
    /// the hit, not a detour (Pallmagia).</summary>
    public const float LethalStepPenalty = 1000f;

    /// <summary>
    /// <see cref="LethalStepPenalty"/> once for every zone over the cell, so cutting through a standing haze inside
    /// a breath cone costs extra (Claret Dragon). Ground already live counts once however many zones overlap, and
    /// half in its margin ring, so a forced crossing goes where two pools meet rather than through the middle of
    /// one (Wyvern Piece's Liquid Hell).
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

    /// <summary>Slack on the arrival estimate, in seconds: the route is a grid path and the character accelerates.</summary>
    private const float ArrivalSlack = 0.3f;

    private const float Diagonal = 1.41421356f;

    /// <summary>How far outside the arena, in yalms, the grid still reaches for a character standing there.</summary>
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

    /// <param name="moveSpeed">Yalms per second; zero disables the arrival check.</param>
    /// <param name="liveBy">The real time, where <paramref name="now"/> is the solve's, ahead of it by the clearance
    /// lead: a zone gone off by this is live ground, not a telegraph. Defaults to <paramref name="now"/>.</param>
    /// <param name="floodLimit">How far along the route, in yalms, the search goes; ground past it is unreachable.</param>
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

        // The floor is rasterised once per shape and kept on the bounds itself.
        hints.Bounds.CopyOutsideMask(center, this.origin, this.cell, this.w, this.h, this.outside);
        this.brokenSteps = hints.Bounds.BrokenSteps;   // for the grid just asked about; kept by reference, never written

        // Which zones touch which cell is the same for every grid of a solve: measured once and shared.
        var touches = hints.ZoneTouches(this.origin, this.cell, this.w, this.h, margin);

        // Which cells are inside ground already live, the margin not counted (see LethalPenalty).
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

    /// <summary>Would a grid built now with these arguments be this one?</summary>
    internal bool BuiltFor(AIHints hints, DateTime deadline, WPos player, float cellSize, float margin, DateTime now, float moveSpeed, DateTime liveBy, float floodLimit = float.MaxValue)
        => this.floodLimit == floodLimit && ReferenceEquals(this.hints, hints) && ReferenceEquals(this.builtBounds, hints.Bounds) && this.builtObstacles == hints.TemporaryObstacles.Count
            && this.builtDeadline == deadline && this.builtPlayer == player && this.cell == cellSize && this.builtMargin == margin
            && this.builtNow == now && this.speed == moveSpeed && this.builtLiveBy == liveBy;

    /// <summary>For each cell outside the floor, how many steps it is from the nearest cell on it; zero for those.</summary>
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

    /// <summary>The zones of <paramref name="zoneMask"/> that fire within <paramref name="seconds"/> by the real clock.
    /// <see cref="dangerIn"/> will not do: it is clamped at the solve's now (Abductor's Aerosnare cone).</summary>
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
    /// Does the route to this cell walk into a telegraph, one the character is not already standing in, that fires
    /// before it is across? By the real clock. Ground already live does not count: the route prices that.
    /// </summary>
    public bool WalksIntoAHit(int x, int z) => this.intoHit[(z * this.w) + x];

    /// <summary>Does the route to this cell step into a telegraph it is across in real time, but not by the lead's clock?</summary>
    public bool LateByTheLead(int x, int z) => this.intoLate[(z * this.w) + x];

    /// <summary>Is this cell off the arena floor? Not the same as <see cref="Blocked"/>: the cell underfoot is
    /// force-unblocked so the flood can start, which makes it walkable, not standable.</summary>
    public bool Outside(int x, int z) => this.outside[(z * this.w) + x];

    public bool Risky(int x, int z) => this.risky[(z * this.w) + x];

    /// <summary>How far the character walks to reach this cell, in yalms: the route's length, not its penalised cost.
    /// Infinity when it cannot.</summary>
    public float CostAt(int x, int z)
    {
        var c = this.length[(z * this.w) + x];
        return c == float.MaxValue ? float.PositiveInfinity : c;
    }

    /// <summary>
    /// The whole route to <paramref name="target"/>, player-exclusive, string-pulled down to its corners. The first
    /// corner is where a mover we steer ourselves aims.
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
    /// May the route jump straight from <paramref name="from"/> to the path cell <paramref name="toIndex"/>? Only if
    /// nothing solid is in the way, the line costs no more than the stretch it replaces (or a detour round a puddle
    /// becomes a step through it: Cursed Resurgence), and it crosses only danger that stretch crosses too
    /// (<paramref name="crossed"/>; Claret Dragon's haze inside a breath cone).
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

        // One cell of slack at the dearest price the line pays: sampling a line and stepping a grid disagree by about
        // a cell, which on lethal ground is a thousand yalms of cost.
        return straight <= (this.cost[toIndex] - fromCost) + (this.cell * dearest);
    }

    /// <summary>Does the straight line to the path cell stay on the floor itself? The grid knows the floor only at cell
    /// centres, so a line it finds walkable can still clip a corner by half a cell (Lauda's notch, edged with fire).</summary>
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

    /// <summary>Dijkstra outward from the player.</summary>
    private void Flood(WPos player)
    {
        if (!this.TryCellOf(player, out var px, out var pz))
            return;

        // the cell we occupy is passable even inside something solid, or the solve returns nothing
        var start = (pz * this.w) + px;
        this.blocked[start] = false;
        this.cost[start] = 0f;
        this.length[start] = 0f;
        var startZones = this.zones[start];   // what the character is standing in: leaving it is not a new hit

        // ... and what it is only standing beside: a cell holds every zone within the margin of it, but stepping into
        // one of those is a hit like any other (Elm Gigas: out of one Ancient Aero line across another due sooner).
        var beside = 0ul;
        for (var k = 0; k < Math.Min(this.hints.ForbiddenZones.Count, 63); ++k)
        {
            var bit = 1ul << k;
            if ((startZones & this.pending & bit) != 0 && !this.hints.ForbiddenZones[k].Contains(player))
                beside |= bit;
        }

        // From outside the floor, each step through outside ground must be nearer the floor than the last, or it is
        // also a way round, along the barrier's ring (Appalling Behavior).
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

                    // A character outside the arena has to cross outside ground to get back in (Lost on the Wind: 1.8
                    // yalms into the death wall). Once inside, nothing leads back out.
                    var escaping = (i == start || this.outside[i]) && this.outside[j] && !this.solid[j]
                        && depth != null && depth[j] < depth[i];
                    if (this.blocked[j] && !escaping)
                        continue;

                    // two floor cells with the floor's edge between them (ArenaBounds.BrokenSteps): not a step
                    if (this.brokenSteps != null && !this.outside[i] && !this.outside[j] && (this.brokenSteps[i] & ArenaBounds.StepBit(dx, dz)) != 0)
                        continue;

                    // No cutting a diagonal between two blocked cells: that is a corner, not a gap. Off the floor only a
                    // solid cell is a corner, or a cell touching the floor diagonally has no way in (Tiny Terror).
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
                        // Would the cell still be safe on arrival?
                        penalty = DangerStepPenalty;
                        var arriving = ((this.length[i] + step) / this.speed) + ArrivalSlack;
                        if (this.speed > 0f && this.dangerIn[j] <= arriving)
                        {
                            penalty = this.LethalPenalty(j);
                            // Only a telegraph still to fire is a hit: ground already live is crossed at a price (Elm Gigas'
                            // capsules). And only one that fires on the step by the real clock: late by the lead alone is
                            // lethal ground at its usual price (Wyvern Piece).
                            var late = this.FiringBy(this.zones[j] & this.pending, arriving);
                            hit = (late & ~startZones) != 0 || this.InsideAny(j, late & beside);
                            lateByLead = !hit && ((this.zones[j] & ~startZones & this.pending) != 0 || this.InsideAny(j, this.zones[j] & beside));
                            // A route that walks into a hit is refused as a destination (WalksIntoAHit), so one that crosses
                            // live ground instead must cost less (Wyvern Piece).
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
