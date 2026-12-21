namespace Minerva;

/// <summary>
/// A piece of a custom arena or AOE (<see cref="ArenaBoundsCustom"/>, <see cref="AOEShapeCustom"/>), in absolute
/// world positions. Ported to match BossmodReborn's <c>Shape</c> family (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public abstract class Shape
{
    /// <summary>
    /// This shape as a polygon relative to <paramref name="center"/>. Every outline goes round the same way: the
    /// clipper unions by winding number, and operands wound opposite ways cancel where they overlap.
    /// </summary>
    public virtual RelSimplifiedComplexPolygon ToPolygon(WPos center)
        => new([new RelPolygonWithHoles(Wound(this.Contour(center), true))]);

    /// <summary>
    /// The loop, reversed if needed: <paramref name="positive"/> for an outline, the other way for a hole. A closing
    /// point that repeats the first is dropped, since an edge of no length breaks the clipper and the boundary index.
    /// </summary>
    protected static List<WDir> Wound(List<WDir> loop, bool positive)
    {
        if (loop.Count > 3 && (loop[^1] - loop[0]).LengthSq() < 1e-6f)
            loop.RemoveAt(loop.Count - 1);
        var twiceArea = 0f;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            twiceArea += (loop[j].X * loop[i].Z) - (loop[i].X * loop[j].Z);
        if ((twiceArea > 0f) != positive)
            loop.Reverse();
        return loop;
    }

    /// <summary>A ring as a polygon with its hole cut out: built from its drawn outline alone it is a disc (Forgiven Treachery's floor).</summary>
    protected RelSimplifiedComplexPolygon RingPolygon(WPos center, WPos ringCenter, float innerRadius, Angle from, int segments)
    {
        var ring = new RelPolygonWithHoles(Wound(this.Contour(center), true));
        if (innerRadius > 0f)
        {
            var inner = Arc(ringCenter, innerRadius, from, from + Angle.TwoPI.Radians(), segments);
            var hole = new List<WDir>(inner.Count);
            for (var i = 0; i < inner.Count; ++i)
                hole.Add(inner[i] - center);
            ring.AddHole(Wound(hole, false));
        }
        return new([ring]);
    }

    protected const int Segments = 60;

    public abstract bool Contains(WPos p);

    public abstract IReadOnlyList<WPos> ContourWorld();

    /// <summary>
    /// Signed distance to the boundary, negative inside. The default walks the contour and is slow: the dodge samples
    /// this per grid cell, so override it where an exact answer exists.
    /// </summary>
    public virtual float SignedDistance(WPos p)
    {
        var contour = this.ContourWorld();
        var n = contour.Count;
        if (n < 2)
            return float.MaxValue;
        var best = float.MaxValue;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = contour[j];
            var ab = contour[i] - a;
            var lenSq = ab.LengthSq();
            var tt = lenSq > 1e-6f ? Math.Clamp(WDir.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
            best = MathF.Min(best, (p - (a + (ab * tt))).Length());
        }

        return this.Contains(p) ? -best : best;
    }

    /// <summary>BMR-compatible: outline as offsets from the given center.</summary>
    public List<WDir> Contour(WPos center)
    {
        var world = this.ContourWorld();
        var result = new List<WDir>(world.Count);
        for (var i = 0; i < world.Count; ++i)
            result.Add(world[i] - center);
        return result;
    }

    // even-odd point-in-polygon on an absolute-world vertex loop
    protected static bool InPolygon(IReadOnlyList<WPos> v, WPos p)
    {
        var inside = false;
        for (int i = 0, j = v.Count - 1; i < v.Count; j = i++)
        {
            if ((v[i].Z > p.Z) != (v[j].Z > p.Z)
                && p.X < (v[j].X - v[i].X) * (p.Z - v[i].Z) / (v[j].Z - v[i].Z) + v[i].X)
                inside = !inside;
        }
        return inside;
    }

    protected static WDir Rotate(WDir d, Angle a)
    {
        var c = MathF.Cos(a.Rad);
        var s = MathF.Sin(a.Rad);
        return new WDir(d.X * c - d.Z * s, d.X * s + d.Z * c);
    }

    protected static List<WPos> Arc(WPos center, float radius, Angle from, Angle to, int segments)
    {
        var pts = new List<WPos>(segments + 1);
        var step = (to - from).Rad / segments;
        for (var i = 0; i <= segments; ++i)
            pts.Add(center + new Angle(from.Rad + step * i).ToDirection() * radius);
        return pts;
    }
}

public sealed class Circle(WPos center, float radius) : Shape
{
    public readonly WPos Center = center;
    public readonly float Radius = radius;
    public override bool Contains(WPos p) => p.InCircle(this.Center, this.Radius);
    public override float SignedDistance(WPos p) => (p - this.Center).Length() - this.Radius;
    public override IReadOnlyList<WPos> ContourWorld() => Arc(this.Center, this.Radius, default, Angle.TwoPI.Radians(), Segments);
}

public sealed class Donut(WPos center, float innerRadius, float outerRadius) : Shape
{
    public readonly WPos Center = center;
    public readonly float InnerRadius = innerRadius;
    public readonly float OuterRadius = outerRadius;
    public override bool Contains(WPos p) => p.InDonut(this.Center, this.InnerRadius, this.OuterRadius);
    public override IReadOnlyList<WPos> ContourWorld() => Arc(this.Center, this.OuterRadius, default, Angle.TwoPI.Radians(), Segments);
    public override RelSimplifiedComplexPolygon ToPolygon(WPos center) => this.RingPolygon(center, this.Center, this.InnerRadius, default, Segments);
}

/// <summary>A tessellated donut (regular annulus). Containment is the analytic ring.</summary>
public sealed class DonutV(WPos center, float innerRadius, float outerRadius, int edges, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;
    public readonly float InnerRadius = innerRadius;
    public readonly float OuterRadius = outerRadius;
    public readonly int Edges = edges;
    public readonly Angle Rotation = rotation;
    public override bool Contains(WPos p) => p.InDonut(this.Center, this.InnerRadius, this.OuterRadius);
    public override IReadOnlyList<WPos> ContourWorld() => Arc(this.Center, this.OuterRadius, this.Rotation, this.Rotation + Angle.TwoPI.Radians(), Math.Max(this.Edges, 3));
    public override RelSimplifiedComplexPolygon ToPolygon(WPos center) => this.RingPolygon(center, this.Center, this.InnerRadius, this.Rotation, Math.Max(this.Edges, 3));
}

public class Rectangle(WPos center, float halfWidth, float halfHeight, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;

    /// <summary>
    /// Mutable, as in BossmodReborn: a fight that breaks its floor zeroes these. A polygon cached from this shape
    /// (<c>ArenaBounds</c> keeps one) must then be rebuilt by the caller.
    /// </summary>
    public float HalfWidth = halfWidth;

    /// <inheritdoc cref="HalfWidth"/>
    public float HalfHeight = halfHeight;

    public readonly Angle Rotation = rotation;

    public override bool Contains(WPos p)
    {
        var local = Rotate(p - this.Center, -this.Rotation);
        return MathF.Abs(local.X) <= this.HalfWidth && MathF.Abs(local.Z) <= this.HalfHeight;
    }

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var w = this.HalfWidth;
        var h = this.HalfHeight;
        return
        [
            this.Center + Rotate(new WDir(-w, -h), this.Rotation),
            this.Center + Rotate(new WDir(w, -h), this.Rotation),
            this.Center + Rotate(new WDir(w, h), this.Rotation),
            this.Center + Rotate(new WDir(-w, h), this.Rotation),
        ];
    }
}

/// <summary>An axis-agnostic rectangle spanning from <paramref name="start"/> to <paramref name="end"/>.</summary>
public sealed class RectangleSE(WPos start, WPos end, float halfWidth)
    : Rectangle((start + (end - start) * 0.5f), halfWidth, (end - start).Length() * 0.5f, Angle.FromDirection(end - start));

public sealed class Square(WPos center, float halfSize, Angle rotation = default) : Rectangle(center, halfSize, halfSize, rotation);

public sealed class Cross(WPos center, float length, float halfWidth, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;
    public readonly float Length = length;
    public readonly float HalfWidth = halfWidth;
    public readonly Angle Rotation = rotation;

    public override bool Contains(WPos p) => (p - this.Center).InCross(this.Rotation.ToDirection(), this.Length, this.HalfWidth);

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var l = this.Length;
        var w = this.HalfWidth;
        WDir[] local =
        [
            new(w, l), new(w, w), new(l, w), new(l, -w), new(w, -w), new(w, -l),
            new(-w, -l), new(-w, -w), new(-l, -w), new(-l, w), new(-w, w), new(-w, l),
        ];
        var result = new WPos[local.Length];
        for (var i = 0; i < local.Length; ++i)
            result[i] = this.Center + Rotate(local[i], this.Rotation);
        return result;
    }
}

/// <summary>A regular polygon of <paramref name="edges"/> sides inscribed in a circle of <paramref name="radius"/>.</summary>
public sealed class Polygon(WPos center, float radius, int edges, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;
    public readonly float Radius = radius;
    public readonly int Edges = edges;
    public readonly Angle Rotation = rotation;

    private WPos[]? vertices;

    /// <summary>Built once: the pathfinder asks <see cref="Contains"/> for every grid cell every frame.</summary>
    private WPos[] Vertices()
    {
        if (this.vertices != null)
            return this.vertices;
        var n = Math.Max(this.Edges, 3);
        var pts = new WPos[n];
        var step = Angle.TwoPI / n;
        for (var i = 0; i < n; ++i)
            pts[i] = this.Center + new Angle(this.Rotation.Rad + step * i).ToDirection() * this.Radius;
        return this.vertices = pts;
    }

    public override bool Contains(WPos p) => InPolygon(this.Vertices(), p);
    public override IReadOnlyList<WPos> ContourWorld() => this.Vertices();
}

/// <summary>A polygon defined by explicit absolute vertices.</summary>
public sealed class PolygonCustom(WPos[] vertices) : Shape
{
    public readonly WPos[] Vertices = vertices;
    public override bool Contains(WPos p) => InPolygon(this.Vertices, p);
    public override IReadOnlyList<WPos> ContourWorld() => this.Vertices;
}

/// <summary>A polygon given as offsets from <c>origin</c>: the form a clipped polygon comes back in.</summary>
public sealed class PolygonCustomRel : Shape
{
    public readonly WDir[] Vertices;
    private readonly WPos[] world;

    public PolygonCustomRel(WDir[] vertices, WPos origin = default)
    {
        this.Vertices = vertices;
        this.world = new WPos[vertices.Length];
        for (var i = 0; i < vertices.Length; ++i)
            this.world[i] = origin + vertices[i];
    }

    public override bool Contains(WPos p) => InPolygon(this.world, p);
    public override IReadOnlyList<WPos> ContourWorld() => this.world;
}

/// <summary>A circular sector from <paramref name="startAngle"/> to <paramref name="endAngle"/>.</summary>
public class Cone(WPos center, float radius, Angle startAngle, Angle endAngle) : Shape
{
    public readonly WPos Center = center;
    public readonly float Radius = radius;
    public readonly Angle StartAngle = startAngle;
    public readonly Angle EndAngle = endAngle;

    public override bool Contains(WPos p)
    {
        if (!p.InCircle(this.Center, this.Radius))
            return false;
        var ang = Angle.FromDirection(p - this.Center);
        var half = (this.EndAngle - this.StartAngle).Rad * 0.5f;
        var mid = new Angle(this.StartAngle.Rad + half);
        return MathF.Abs((ang - mid).Normalized().Rad) <= MathF.Abs(half);
    }

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var pts = new List<WPos> { this.Center };
        pts.AddRange(Arc(this.Center, this.Radius, this.StartAngle, this.EndAngle, Segments));
        return pts;
    }
}

/// <summary>A cone specified by a center direction and half-angle.</summary>
public sealed class ConeHA(WPos center, float radius, Angle centerDir, Angle halfAngle)
    : Cone(center, radius, centerDir - halfAngle, centerDir + halfAngle);

/// <summary>A tessellated cone by center direction + half-angle (containment identical to <see cref="ConeHA"/>).</summary>
public sealed class ConeV(WPos center, float radius, Angle centerDir, Angle halfAngle, int edges) : Shape
{
    public readonly int Edges = edges;
    private readonly ConeHA cone = new(center, radius, centerDir, halfAngle);
    public override bool Contains(WPos p) => this.cone.Contains(p);
    public override IReadOnlyList<WPos> ContourWorld() => this.cone.ContourWorld();
}

/// <summary>A ring segment: inside the annulus and within the angular sector.</summary>
public class DonutSegment(WPos center, float innerRadius, float outerRadius, Angle startAngle, Angle endAngle) : Shape
{
    public readonly WPos Center = center;
    public readonly float InnerRadius = innerRadius;
    public readonly float OuterRadius = outerRadius;
    public readonly Angle StartAngle = startAngle;
    public readonly Angle EndAngle = endAngle;

    public override bool Contains(WPos p)
    {
        if (!p.InDonut(this.Center, this.InnerRadius, this.OuterRadius))
            return false;
        var ang = Angle.FromDirection(p - this.Center);
        var half = (this.EndAngle - this.StartAngle).Rad * 0.5f;
        var mid = new Angle(this.StartAngle.Rad + half);
        return MathF.Abs((ang - mid).Normalized().Rad) <= MathF.Abs(half);
    }

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var pts = new List<WPos>();
        pts.AddRange(Arc(this.Center, this.OuterRadius, this.StartAngle, this.EndAngle, Segments));
        var inner = Arc(this.Center, this.InnerRadius, this.StartAngle, this.EndAngle, Segments);
        for (var i = inner.Count - 1; i >= 0; --i)
            pts.Add(inner[i]);
        return pts;
    }

    /// <summary>Exact and constant-time: a line-of-sight safe zone is a union of these, solved every frame.</summary>
    public override float SignedDistance(WPos p)
    {
        var v = p - this.Center;
        var dist = v.Length();
        var halfSigned = (this.EndAngle - this.StartAngle).Rad * 0.5f;
        var half = MathF.Abs(halfSigned);
        var mid = new Angle(this.StartAngle.Rad + halfSigned);
        var signedOff = (Angle.FromDirection(v) - mid).Normalized().Rad;
        var off = MathF.Abs(signedOff);
        var radial = MathF.Max(this.InnerRadius - dist, dist - this.OuterRadius);

        if (off <= half)
        {
            // Near an edge the closest way out is sideways. Both terms are negative here, so the nearer is the larger.
            var toEdge = -dist * MathF.Sin(half - off);
            return MathF.Max(radial, toEdge);
        }

        // outside the wedge — measure to the nearer straight edge, clamped to the ring
        var edge = new Angle(mid.Rad + (half * (signedOff < 0f ? -1f : 1f))).ToDirection();
        var along = Math.Clamp(WDir.Dot(v, edge), this.InnerRadius, this.OuterRadius);
        return (v - (edge * along)).Length();
    }
}

/// <summary><paramref name="edges"/> is ignored: <see cref="DonutSegment"/> tessellates at a fixed resolution.</summary>
public sealed class DonutSegmentV(WPos center, float innerRadius, float outerRadius, Angle centerDir, Angle halfAngle, int edges)
    : DonutSegment(center, innerRadius, outerRadius, centerDir - halfAngle, centerDir + halfAngle);

/// <summary>A ring segment specified by a center direction and half-angle.</summary>
public sealed class DonutSegmentHA(WPos center, float innerRadius, float outerRadius, Angle centerDir, Angle halfAngle)
    : DonutSegment(center, innerRadius, outerRadius, centerDir - halfAngle, centerDir + halfAngle);

public sealed class Ellipse(WPos center, float halfWidth, float halfHeight, int edges, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;
    public readonly float HalfWidth = halfWidth;
    public readonly float HalfHeight = halfHeight;
    public readonly Angle Rotation = rotation;

    public override bool Contains(WPos p)
    {
        var local = Rotate(p - this.Center, -this.Rotation);
        var x = local.X / this.HalfWidth;
        var z = local.Z / this.HalfHeight;
        return x * x + z * z <= 1f;
    }

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var n = Math.Max(this.Edges, 12);
        var pts = new WPos[n];
        var step = Angle.TwoPI / n;
        for (var i = 0; i < n; ++i)
        {
            var a = step * i;
            pts[i] = this.Center + Rotate(new WDir(this.HalfWidth * MathF.Sin(a), this.HalfHeight * MathF.Cos(a)), this.Rotation);
        }
        return pts;
    }

    public int Edges = edges;
}

/// <summary>A stadium/capsule: a rectangle of half-length <paramref name="halfHeight"/> with rounded ends of radius <paramref name="halfWidth"/>.</summary>
public sealed class Capsule(WPos center, float halfHeight, float halfWidth, int edges, Angle rotation = default) : Shape
{
    public readonly WPos Center = center;
    public readonly float HalfHeight = halfHeight;
    public readonly float HalfWidth = halfWidth;
    public readonly Angle Rotation = rotation;

    public override bool Contains(WPos p)
    {
        // distance from the core segment (center ± halfHeight along the facing) must be within halfWidth
        var dir = this.Rotation.ToDirection();
        var a = this.Center + dir * this.HalfHeight;
        var b = this.Center - dir * this.HalfHeight;
        var ab = b - a;
        var t = Math.Clamp((p - a).Dot(ab) / ab.LengthSq(), 0f, 1f);
        return (p - (a + ab * t)).Length() <= this.HalfWidth;
    }

    public override IReadOnlyList<WPos> ContourWorld()
    {
        var dir = this.Rotation.ToDirection();
        var a = this.Center + dir * this.HalfHeight;
        var b = this.Center - dir * this.HalfHeight;
        var fwd = this.Rotation;
        var pts = new List<WPos>();
        pts.AddRange(Arc(a, this.HalfWidth, fwd - 90f.Degrees(), fwd + 90f.Degrees(), Segments / 2));
        pts.AddRange(Arc(b, this.HalfWidth, fwd + 90f.Degrees(), fwd + 270f.Degrees(), Segments / 2));
        return pts;
    }

    public int Edges = edges;
}
