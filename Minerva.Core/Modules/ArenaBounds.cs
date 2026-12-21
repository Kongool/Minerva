namespace Minerva;

/// <summary>The playable floor of an arena, centred on the module's arena centre.</summary>
public abstract class ArenaBounds(float radius, float extent = -1f)
{
    /// <summary>
    /// BossmodReborn's radius, which ported modules compare: a square's longer half-side, not its corner distance
    /// (Moko the Restless tests <c>Bounds.Radius &gt; 21</c> on a 20y square).
    /// </summary>
    public readonly float Radius = radius;

    /// <summary>The furthest the floor reaches from its centre, corners included: what the radar fits and the solver searches.</summary>
    public readonly float Extent = extent >= 0f ? extent : radius;

    /// <summary>Cell size of the pathfinding grid, in yalms. Modules size a "stand here" cell by it (<see cref="SDPrecisePosition"/>).</summary>
    public float MapResolution { get; init; } = 0.5f;

    /// <summary>How far a tessellated curve may sit from the true one, in yalms.</summary>
    public float MaxApproxError => this.MapResolution * 0.05f * this.Radius;

    /// <summary>The boundary as a polygon relative to the arena centre, built once from <see cref="Contour"/>.</summary>
    public RelSimplifiedComplexPolygon Shape
        => field ??= new([new RelPolygonWithHoles([.. ContourOffsets(this.Contour(default))])]);

    private static IEnumerable<WDir> ContourOffsets(IReadOnlyList<WPos> contour)
    {
        foreach (var p in contour)
            yield return new WDir(p.X, p.Z);
    }

    /// <summary>An offset from the centre, pulled back to the boundary when it is outside.</summary>
    public WDir ClampToBounds(WDir offset)
    {
        var len = offset.Length();
        if (len < 1e-4f)
            return offset;
        var dir = offset / len;
        var reach = this.IntersectRay(default, default, dir);
        return len <= reach ? offset : dir * reach;
    }

    private bool[]? outsideMask;
    private WPos maskCenter, maskOrigin;
    private float maskCell;
    private int maskW, maskH;

    /// <summary>
    /// Fill <paramref name="into"/> with "this cell is off the floor". Cached: the pathfinder asks every frame and a
    /// bounds object never changes shape.
    /// </summary>
    public void CopyOutsideMask(WPos center, WPos origin, float cell, int w, int h, bool[] into)
    {
        if (this.outsideMask == null || this.maskW != w || this.maskH != h || this.maskCell != cell
            || !this.maskCenter.AlmostEqual(center, 0.01f) || !this.maskOrigin.AlmostEqual(origin, 0.01f))
        {
            var mask = new bool[w * h];
            for (var z = 0; z < h; ++z)
            {
                for (var x = 0; x < w; ++x)
                {
                    var p = new WPos(origin.X + (x * cell), origin.Z + (z * cell));
                    mask[(z * w) + x] = !this.Contains(center, p);
                }
            }

            this.outsideMask = mask;
            this.brokenSteps = this.FindBrokenSteps(center, origin, cell, w, h, mask);
            this.maskCenter = center;
            this.maskOrigin = origin;
            this.maskCell = cell;
            this.maskW = w;
            this.maskH = h;
        }

        Array.Copy(this.outsideMask, into, Math.Min(this.outsideMask.Length, into.Length));
    }

    private byte[]? brokenSteps;

    /// <summary>
    /// For the grid last given to <see cref="CopyOutsideMask"/>: per cell, a <see cref="StepBit"/> for each neighbour on
    /// the floor whose straight step leaves it, as at the notch where a round platform meets a ring (Forgiven
    /// Treachery). Null when the floor has no such step.
    /// </summary>
    public byte[]? BrokenSteps => this.brokenSteps;

    /// <summary>The bit in <see cref="BrokenSteps"/> for the neighbour at (<paramref name="dx"/>, <paramref name="dz"/>).</summary>
    public static int StepBit(int dx, int dz)
    {
        var k = ((dz + 1) * 3) + dx + 1;
        return 1 << (k > 4 ? k - 1 : k);
    }

    private byte[]? FindBrokenSteps(WPos center, WPos origin, float cell, int w, int h, bool[] outside)
    {
        byte[]? broken = null;
        for (var z = 0; z < h; ++z)
        {
            for (var x = 0; x < w; ++x)
            {
                var i = (z * w) + x;
                if (outside[i])
                    continue;

                // each pair once: east, south, and the two southward diagonals
                for (var d = 0; d < 4; ++d)
                {
                    var dx = d == 3 ? -1 : d == 1 ? 0 : 1;
                    var dz = d == 0 ? 0 : 1;
                    var nx = x + dx;
                    var nz = z + dz;
                    if (nx < 0 || nx >= w || nz >= h)
                        continue;
                    var j = (nz * w) + nx;
                    // only where the floor's edge is near: a step with floor all round both ends cannot cross it
                    if (outside[j] || (!NearOutside(outside, w, h, x, z) && !NearOutside(outside, w, h, nx, nz)))
                        continue;

                    var a = new WPos(origin.X + (x * cell), origin.Z + (z * cell));
                    var step = new WDir(dx * cell, dz * cell);
                    var parts = dx != 0 && dz != 0 ? 6 : 4;   // about a quarter of a yalm apart on a one-yalm grid
                    for (var s = 1; s < parts; ++s)
                    {
                        if (this.Contains(center, a + (step * ((float)s / parts))))
                            continue;
                        broken ??= new byte[w * h];
                        broken[i] |= (byte)StepBit(dx, dz);
                        broken[j] |= (byte)StepBit(-dx, -dz);
                        break;
                    }
                }
            }
        }

        return broken;
    }

    private static bool NearOutside(bool[] outside, int w, int h, int x, int z)
    {
        for (var dz = -1; dz <= 1; ++dz)
        {
            for (var dx = -1; dx <= 1; ++dx)
            {
                var nx = x + dx;
                var nz = z + dz;
                if (nx >= 0 && nx < w && nz >= 0 && nz < h && outside[(nz * w) + nx])
                    return true;
            }
        }

        return false;
    }

    // The floor on the lattice ArenaPathfinder.Doorway walks; see LatticeInside.
    private bool[]? latticeInside;
    private WPos latticeCenter;
    private float latticeCell;
    private int latticeSteps;

    /// <summary>
    /// Which lattice points from -<see cref="Extent"/> to +<see cref="Extent"/> round <paramref name="center"/> are on
    /// the floor: index (i * steps) + j for the i-th x and j-th z. Built by the same repeated addition as the loops
    /// that read it, and cached.
    /// </summary>
    internal bool[] LatticeInside(WPos center, float cell, out int steps)
    {
        if (this.latticeInside == null || this.latticeCenter != center || this.latticeCell != cell)
        {
            var r = this.Extent;
            var n = 0;
            for (var x = -r; x <= r; x += cell)
                ++n;
            var inside = new bool[n * n];
            var i = 0;
            for (var x = -r; x <= r; x += cell, ++i)
            {
                var j = 0;
                for (var z = -r; z <= r; z += cell, ++j)
                    inside[(i * n) + j] = this.Contains(center, center + new WDir(x, z));
            }

            this.latticeInside = inside;
            this.latticeCenter = center;
            this.latticeCell = cell;
            this.latticeSteps = n;
        }

        steps = this.latticeSteps;
        return this.latticeInside;
    }

    public abstract bool Contains(WPos center, WPos point);

    /// <summary>
    /// The floor with its outer edge pulled in by <paramref name="margin"/> yalms, for an edge that kills (see
    /// <c>ModuleBase.BarrierMargin</c>). Inner obstacles stay; a shape that cannot shrink comes back unchanged.
    /// </summary>
    public virtual ArenaBounds Inset(float margin) => this;

    /// <summary>BossmodReborn's form: is an offset from the arena centre inside?</summary>
    public virtual bool Contains(in WDir offset) => this.Contains(default, new WPos(offset.X, offset.Z));

    /// <summary>
    /// BossmodReborn's form: distance from an offset from the arena centre to the boundary along
    /// <paramref name="dir"/>, to about a centimetre. 0 if the origin is outside.
    /// </summary>
    public float IntersectRay(WDir originOffset, WDir dir)
    {
        var centre = new WPos(0f, 0f);
        return this.IntersectRay(centre, centre + originOffset, dir);
    }

    public float IntersectRay(WPos center, WPos origin, WDir dir)
    {
        if (!this.Contains(center, origin))
            return 0f;
        var far = this.Extent * 2f + 1f;
        var lo = 0f;
        var hi = far;
        if (this.Contains(center, origin + far * dir))
            return far;
        for (var i = 0; i < 24; ++i) // 24 halvings of <=81y is well under a centimetre
        {
            var mid = 0.5f * (lo + hi);
            if (this.Contains(center, origin + mid * dir))
                lo = mid;
            else
                hi = mid;
        }
        return lo;
    }

    /// <summary>Closed outer boundary polygon in world space, given the arena center.</summary>
    public abstract IReadOnlyList<WPos> Contour(WPos center);

    /// <summary>Inner boundary loop for ring arenas (a donut hole), or null when the field is solid.</summary>
    public virtual IReadOnlyList<WPos>? InnerContour(WPos center) => null;

    /// <summary>Holes in the floor, such as boulders and pillars; a ring's one hole is <see cref="InnerContour"/>.</summary>
    public virtual IReadOnlyList<IReadOnlyList<WPos>> Obstacles(WPos center) => [];

    protected static List<WPos> Circle(WPos center, float radius, int segments = 60)
    {
        var pts = new List<WPos>(segments + 1);
        var step = Angle.TwoPI / segments;
        for (var i = 0; i <= segments; ++i)
        {
            var a = new Angle(step * i);
            pts.Add(center + a.ToDirection() * radius);
        }
        return pts;
    }
}

public sealed class ArenaBoundsCircle(float radius) : ArenaBounds(radius)
{
    public override bool Contains(WPos center, WPos point) => point.InCircle(center, this.Radius);
    public override IReadOnlyList<WPos> Contour(WPos center) => Circle(center, this.Radius);
    public override ArenaBounds Inset(float margin) => new ArenaBoundsCircle(MathF.Max(this.Radius - margin, 0f)) { MapResolution = this.MapResolution };
}

/// <summary><c>mapResolution</c> and <c>allowObstacleMap</c> are BossmodReborn's and ignored.</summary>
public sealed class ArenaBoundsSquare(float halfWidth, Angle rotation = default, float mapResolution = 0.5f, bool allowObstacleMap = false) : ArenaBounds(halfWidth, halfWidth * 1.41421356f)
{
    public readonly float HalfWidth = halfWidth;
    public readonly Angle Rotation = rotation;

    // The square's own axes, so a turned square is not tested as an upright one (Malacoda, Pilgrim's Traverse 90).
    private readonly WDir axisZ = rotation.ToDirection();
    private readonly WDir axisX = rotation.ToDirection().OrthoL();

    public override bool Contains(WPos center, WPos point)
    {
        var d = point - center;
        return MathF.Abs(d.Dot(this.axisX)) <= this.HalfWidth && MathF.Abs(d.Dot(this.axisZ)) <= this.HalfWidth;
    }

    public override ArenaBounds Inset(float margin)
        => new ArenaBoundsSquare(MathF.Max(this.HalfWidth - margin, 0f), this.Rotation) { MapResolution = this.MapResolution };

    public override IReadOnlyList<WPos> Contour(WPos center)
    {
        var x = this.axisX * this.HalfWidth;
        var z = this.axisZ * this.HalfWidth;
        return [center - x - z, center + x - z, center + x + z, center - x + z];
    }
}

public sealed class ArenaBoundsRect(float halfWidth, float halfHeight)
    : ArenaBounds(MathF.Max(halfWidth, halfHeight), MathF.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight))
{
    public readonly float HalfWidth = halfWidth;
    public readonly float HalfHeight = halfHeight;

    public override bool Contains(WPos center, WPos point)
        => MathF.Abs(point.X - center.X) <= this.HalfWidth && MathF.Abs(point.Z - center.Z) <= this.HalfHeight;

    public override IReadOnlyList<WPos> Contour(WPos center)
    {
        var w = this.HalfWidth;
        var h = this.HalfHeight;
        return
        [
            new(center.X - w, center.Z - h),
            new(center.X + w, center.Z - h),
            new(center.X + w, center.Z + h),
            new(center.X - w, center.Z + h),
        ];
    }
}

public sealed class ArenaBoundsDonut(float innerRadius, float outerRadius) : ArenaBounds(outerRadius)
{
    public readonly float InnerRadius = innerRadius;
    public readonly float OuterRadius = outerRadius;

    public override bool Contains(WPos center, WPos point) => point.InDonut(center, this.InnerRadius, this.OuterRadius);
    public override IReadOnlyList<WPos> Contour(WPos center) => Circle(center, this.OuterRadius);
    public override IReadOnlyList<WPos> InnerContour(WPos center) => Circle(center, this.InnerRadius);
}

/// <summary>A polygon arena, convex or concave. Vertices are offsets from the arena centre, as in BossmodReborn.</summary>
public sealed class ArenaBoundsPolygon(params WDir[] offsets) : ArenaBounds(MaxAxisOf(offsets), MaxRadiusOf(offsets))
{
    public readonly WDir[] Offsets = offsets;

    public override bool Contains(WPos center, WPos point)
    {
        var px = point.X - center.X;
        var pz = point.Z - center.Z;
        var inside = false;
        var v = this.Offsets;
        for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
        {
            // edge (v[j] -> v[i]) crosses the horizontal ray to +X from the test point?
            if ((v[i].Z > pz) != (v[j].Z > pz)
                && px < (v[j].X - v[i].X) * (pz - v[i].Z) / (v[j].Z - v[i].Z) + v[i].X)
                inside = !inside;
        }
        return inside;
    }

    public override IReadOnlyList<WPos> Contour(WPos center)
    {
        var pts = new WPos[this.Offsets.Length];
        for (var i = 0; i < this.Offsets.Length; ++i)
            pts[i] = center + this.Offsets[i];
        return pts;
    }

    private static float MaxRadiusOf(WDir[] offsets)
    {
        var max = 0f;
        foreach (var o in offsets)
            max = MathF.Max(max, o.Length());
        return max;
    }

    private static float MaxAxisOf(WDir[] offsets)
    {
        var max = 0f;
        foreach (var o in offsets)
            max = MathF.Max(max, MathF.Max(MathF.Abs(o.X), MathF.Abs(o.Z)));
        return max;
    }
}

/// <summary>
/// An arena of absolute-world <see cref="Shape"/>s: inside any union shape and outside every difference shape. Matches
/// BossmodReborn's <c>ArenaBoundsCustom</c> constructor (BSD-3; see THIRD-PARTY-NOTICES.txt). The centre a module
/// passes is ignored, and <see cref="Contour"/> is only the largest union shape's outline.
/// </summary>
public sealed class ArenaBoundsCustom : ArenaBounds
{
    public readonly Shape[] UnionShapes;
    public readonly Shape[] DifferenceShapes;

    /// <summary>BossmodReborn's third array: pieces put back after the differences are cut, such as an island in a hole.</summary>
    public readonly Shape[] AdditionalShapes;

    /// <summary>The player's hitbox: how far BossmodReborn's AdjustForHitbox flags move a floor's edge.</summary>
    public const float HitboxRadius = 0.5f;

    /// <summary>Bounding-box centre of the union operands — what modules pass as the arena centre.</summary>
    public readonly WPos Center;

    private RelSimplifiedComplexPolygon? polygon;

    /// <summary>The union minus the differences as one polygon relative to <see cref="Center"/>, built on first use.</summary>
    public RelSimplifiedComplexPolygon Polygon
        => this.polygon ??= PolygonClipper.GetCombinedPolygon(this.Center, this.UnionShapes, this.DifferenceShapes, this.AdditionalShapes.Length > 0 ? this.AdditionalShapes : null);

    /// <summary>The union is a many-sided polygon standing in for a circle, so a renderer can draw one smooth curve.</summary>
    public bool IsCircle { get; init; }

    public ArenaBoundsCustom(Shape[] UnionShapes, Shape[]? DifferenceShapes = null, Shape[]? AdditionalShapes = null, float MapResolution = 0.5f, float ScaleFactor = 1f, bool AllowObstacleMap = false, float Offset = default, bool AdjustForHitboxInwards = false, bool AdjustForHitboxOutwards = false)
        : base(ComputeAxisExtent(All(UnionShapes, AdditionalShapes)) + HitboxMove(AdjustForHitboxInwards, AdjustForHitboxOutwards), ComputeRadius(All(UnionShapes, AdditionalShapes)) + HitboxMove(AdjustForHitboxInwards, AdjustForHitboxOutwards))
    {
        this.UnionShapes = UnionShapes;
        this.DifferenceShapes = DifferenceShapes ?? [];
        this.AdditionalShapes = AdditionalShapes ?? [];
        this.Center = ComputeCenter(All(UnionShapes, AdditionalShapes));
        this.MapResolution = MapResolution;

        // BossmodReborn's hitbox flags: pieces are drawn to the walls, but a character's centre stops half a yalm short
        // (Forgiven Treachery's walkway). Every edge of the union less the differences moves; additional pieces do not.
        var move = HitboxMove(AdjustForHitboxInwards, AdjustForHitboxOutwards);
        if (move != 0f)
        {
            var (outlines, holes, islands) = MoveEdges(this.Center, UnionShapes, this.DifferenceShapes, move);
            if (outlines.Length > 0)
            {
                this.UnionShapes = outlines;
                this.DifferenceShapes = holes;
                if (islands.Length > 0)
                    this.AdditionalShapes = [.. this.AdditionalShapes, .. islands];
            }
        }
    }

    /// <summary>
    /// <paramref name="union"/> less <paramref name="differences"/> with every edge moved by <paramref name="by"/> yalms;
    /// negative shrinks the floor. Floor standing inside a hole comes back as an island.
    /// </summary>
    private static (Shape[] Outlines, Shape[] Holes, Shape[] Islands) MoveEdges(WPos center, Shape[] union, Shape[] differences, float by)
    {
        var moved = PolygonClipper.GetCombinedPolygon(center, union, differences.Length > 0 ? differences : null).Offset(by, Clipper2Lib.JoinType.Round);
        var outlines = new List<Shape>();
        var holes = new List<Shape>();
        var islands = new List<Shape>();
        var holeLoops = new List<WDir[]>();
        foreach (var part in moved.Parts)
            for (var h = 0; h < part.HoleStarts.Count; ++h)
                holeLoops.Add(part.Interior(h).ToArray());
        foreach (var part in moved.Parts)
        {
            var exterior = part.Exterior.ToArray();
            if (exterior.Length < 3)
                continue;
            var piece = new PolygonCustomRel(exterior, center);
            var inAHole = false;
            foreach (var loop in holeLoops)
                inAHole |= InLoop(loop, exterior[0]);
            (inAHole ? islands : outlines).Add(piece);
        }
        foreach (var loop in holeLoops)
            holes.Add(new PolygonCustomRel(loop, center));
        return ([.. outlines], [.. holes], [.. islands]);

        static bool InLoop(WDir[] loop, WDir p)
        {
            var inside = false;
            for (int i = 0, j = loop.Length - 1; i < loop.Length; j = i++)
            {
                if ((loop[i].Z > p.Z) != (loop[j].Z > p.Z) && p.X < ((loop[j].X - loop[i].X) * (p.Z - loop[i].Z) / (loop[j].Z - loop[i].Z)) + loop[i].X)
                    inside = !inside;
            }
            return inside;
        }
    }

    // how far the flags move the edges, and the floor's extent with them: the grid is laid out from the extent
    private static float HitboxMove(bool inwards, bool outwards) => inwards ? -HitboxRadius : outwards ? HitboxRadius : 0f;

    private static Shape[] All(Shape[] union, Shape[]? additional) => additional is { Length: > 0 } ? [.. union, .. additional] : union;

    /// <summary>
    /// The outline of <paramref name="union"/> moved by <paramref name="by"/> yalms (negative pulls it in), holes left
    /// where they are. The outlines are offset together: alone, a piece with no area comes back bigger.
    /// </summary>
    private static (Shape[] Outlines, Shape[] Holes) MoveOutline(WPos center, Shape[] union, Shape[] differences, float by, Clipper2Lib.JoinType join)
    {
        var outlines = new List<Shape>();
        var holes = new List<Shape>(differences);
        var solid = new RelSimplifiedComplexPolygon();
        foreach (var part in PolygonClipper.GetCombinedPolygon(center, union).Parts)
        {
            solid.Parts.Add(new RelPolygonWithHoles([.. part.Exterior]));
            for (var h = 0; h < part.HoleStarts.Count; ++h)
                holes.Add(new PolygonCustomRel(part.Interior(h).ToArray(), center));
        }
        foreach (var part in solid.Offset(by, join).Parts)
        {
            outlines.Add(new PolygonCustomRel(part.Exterior.ToArray(), center));
            for (var h = 0; h < part.HoleStarts.Count; ++h)
                holes.Add(new PolygonCustomRel(part.Interior(h).ToArray(), center));
        }
        return ([.. outlines], [.. holes]);
    }

    private static WPos ComputeCenter(Shape[] shapes)
    {
        var min = new WPos(float.MaxValue, float.MaxValue);
        var max = new WPos(float.MinValue, float.MinValue);
        foreach (var s in shapes)
        {
            var (smin, smax) = Bounds(s.ContourWorld());
            min = new WPos(MathF.Min(min.X, smin.X), MathF.Min(min.Z, smin.Z));
            max = new WPos(MathF.Max(max.X, smax.X), MathF.Max(max.Z, smax.Z));
        }
        return min + (max - min) * 0.5f;
    }

    /// <summary>Measured from this arena's own <see cref="Center"/>, since the shapes are in world space.</summary>
    public override bool Contains(in WDir offset) => this.Contains(this.Center, this.Center + offset);

    public override bool Contains(WPos center, WPos point)
    {
        foreach (var s in this.AdditionalShapes)
            if (s.Contains(point))
                return true;
        var inside = false;
        foreach (var s in this.UnionShapes)
            if (s.Contains(point)) { inside = true; break; }
        if (!inside)
            return false;
        foreach (var s in this.DifferenceShapes)
            if (s.Contains(point))
                return false;
        return true;
    }

    public override IReadOnlyList<WPos> Contour(WPos center) => LargestShape(this.UnionShapes).ContourWorld();

    /// <summary>
    /// A floor built of <see cref="Polygon"/>s shrinks each about its own centre. Any other floor shrinks as one
    /// outline: piece by piece would cut apart pieces that only touch (Lauda's side nubs).
    /// </summary>
    public override ArenaBounds Inset(float margin)
    {
        var union = new Shape[this.UnionShapes.Length];
        var polygons = true;
        for (var i = 0; i < union.Length && polygons; ++i)
        {
            if (this.UnionShapes[i] is Polygon p)
                union[i] = new Polygon(p.Center, MathF.Max(p.Radius - margin, 0f), p.Edges, p.Rotation);
            else
                polygons = false;
        }
        if (polygons)
            return new ArenaBoundsCustom(union, this.DifferenceShapes, this.AdditionalShapes, MapResolution: this.MapResolution) { IsCircle = this.IsCircle };

        var (outlines, holes) = MoveOutline(this.Center, this.UnionShapes, this.DifferenceShapes, -margin, Clipper2Lib.JoinType.Miter);
        return outlines.Length == 0 ? this : new ArenaBoundsCustom(outlines, holes, this.AdditionalShapes, MapResolution: this.MapResolution);
    }

    public override IReadOnlyList<IReadOnlyList<WPos>> Obstacles(WPos center)
    {
        var n = this.DifferenceShapes.Length;
        if (n == 0)
            return [];
        var contours = new IReadOnlyList<WPos>[n];
        for (var i = 0; i < n; ++i)
            contours[i] = this.DifferenceShapes[i].ContourWorld();
        return contours;
    }

    private static Shape LargestShape(Shape[] shapes)
    {
        Shape best = shapes[0];
        var bestExtent = -1f;
        foreach (var s in shapes)
        {
            var (min, max) = Bounds(s.ContourWorld());
            var extent = (max - min).LengthSq();
            if (extent > bestExtent) { bestExtent = extent; best = s; }
        }
        return best;
    }

    // BossmodReborn's radius for a custom floor: the furthest its outline reaches along either axis from the centre
    private static float ComputeAxisExtent(Shape[] shapes)
    {
        var center = ComputeCenter(shapes);
        var extent = 0f;
        foreach (var s in shapes)
        {
            var contour = s.ContourWorld();
            for (var i = 0; i < contour.Count; ++i)
                extent = MathF.Max(extent, MathF.Max(MathF.Abs(contour[i].X - center.X), MathF.Abs(contour[i].Z - center.Z)));
        }
        return extent;
    }

    /// <summary>The furthest any boundary point sits from the centre; half the bounding box's diagonal would overstate a circle.</summary>
    private static float ComputeRadius(Shape[] shapes)
    {
        var center = ComputeCenter(shapes);
        var radius = 0f;
        foreach (var s in shapes)
        {
            var contour = s.ContourWorld();
            for (var i = 0; i < contour.Count; ++i)
                radius = MathF.Max(radius, (contour[i] - center).Length());
        }
        return radius;
    }

    private static (WPos min, WPos max) Bounds(IReadOnlyList<WPos> pts)
    {
        var min = new WPos(float.MaxValue, float.MaxValue);
        var max = new WPos(float.MinValue, float.MinValue);
        foreach (var p in pts)
        {
            min = new WPos(MathF.Min(min.X, p.X), MathF.Min(min.Z, p.Z));
            max = new WPos(MathF.Max(max.X, p.X), MathF.Max(max.Z, p.Z));
        }
        return (min, max);
    }
}
