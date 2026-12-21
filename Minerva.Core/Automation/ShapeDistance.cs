namespace Minerva;

/// <summary>
/// A signed distance over the XZ plane: negative inside the shape (forbidden), positive outside. The "Inverted"
/// variants forbid the complement. Ported to match BossmodReborn's <c>ShapeDistance</c> family
/// (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public abstract class ShapeDistance
{
    public abstract float Distance(WPos p);

    public bool Contains(WPos p) => this.Distance(p) <= 0f;

    /// <summary>
    /// A circle holding everything this shape forbids, so the solver can skip cells outside it. Null when the shape
    /// cannot promise its distance out there is at least the distance to the circle (anything inverted, the yes/no checks).
    /// </summary>
    public virtual (WPos Center, float Radius)? Bounds() => null;

    /// <summary>A circle holding both of these: the larger one alone when it already holds the other.</summary>
    internal static (WPos Center, float Radius) Enclose((WPos Center, float Radius) a, (WPos Center, float Radius) b)
    {
        var d = (b.Center - a.Center).Length();
        if (d + b.Radius <= a.Radius)
            return a;
        if (d + a.Radius <= b.Radius)
            return b;
        var radius = (d + a.Radius + b.Radius) * 0.5f;
        return (a.Center + ((b.Center - a.Center) * ((radius - a.Radius) / d)), radius);
    }
}

/// <summary>
/// A real distance for a union of <see cref="Shape"/>s less a difference, so the dodge knows which way cover lies
/// (<see cref="SDShapeCheck"/> only says inside or out).
/// </summary>
public sealed class SDShapeSet : ShapeDistance
{
    private readonly Shape[] union;
    private readonly Shape[] difference;
    private readonly bool invert;

    public SDShapeSet(IReadOnlyList<Shape> union, IReadOnlyList<Shape> difference, bool invert)
    {
        this.union = [.. union];
        this.difference = [.. difference];
        this.invert = invert;
    }

    public override float Distance(WPos p)
    {
        if (this.union.Length == 0)
            return this.invert ? -1f : 1f;

        var d = float.MaxValue;
        for (var i = 0; i < this.union.Length; ++i)
            d = MathF.Min(d, this.union[i].SignedDistance(p));

        for (var i = 0; i < this.difference.Length; ++i)
            d = MathF.Max(d, -this.difference[i].SignedDistance(p));

        // an inverted zone marks the safe ground, so flip it: negative is always forbidden
        return this.invert ? -d : d;
    }

}

public sealed class SDCircle(WPos origin, float radius) : ShapeDistance
{
    public override float Distance(WPos p) => (p - origin).Length() - radius;
    public override (WPos Center, float Radius)? Bounds() => (origin, radius);
}

public sealed class SDInvertedCircle(WPos origin, float radius) : ShapeDistance
{
    public override float Distance(WPos p) => radius - (p - origin).Length();
}

/// <summary>
/// An arena's floor grown by <paramref name="grow"/>, as one solid block: a critical engagement's wall to someone
/// shut outside. Inside or out only (±1).
/// </summary>
public sealed class SDArenaFloor(ArenaBounds bounds, WPos center, float grow) : ShapeDistance
{
    private readonly ArenaBounds grown = bounds.Inset(-grow);

    public override float Distance(WPos p) => this.grown.Contains(center, p) ? -1f : 1f;
}

public sealed class SDDonut(WPos origin, float innerRadius, float outerRadius) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var d = (p - origin).Length();
        return MathF.Max(innerRadius - d, d - outerRadius); // ≤0 within the ring
    }

    public override (WPos Center, float Radius)? Bounds() => outerRadius >= 0f ? (origin, outerRadius) : null;
}

/// <summary>Inverse of <see cref="SDDonut"/>: safe inside the ring, forbidden everywhere else.</summary>
public sealed class SDInvertedDonut(WPos origin, float innerRadius, float outerRadius) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var d = (p - origin).Length();
        return -MathF.Max(innerRadius - d, d - outerRadius);
    }
}

public sealed class SDRect : ShapeDistance
{
    private readonly WPos origin;
    private readonly WDir dir;      // forward
    private readonly WDir normal;   // left
    private readonly float lenFront, lenBack, halfWidth;

    public SDRect(WPos origin, WDir direction, float lenFront, float lenBack, float halfWidth)
    {
        this.origin = origin;
        this.dir = direction;
        this.normal = direction.OrthoL();
        this.lenFront = lenFront;
        this.lenBack = lenBack;
        this.halfWidth = halfWidth;
    }

    public SDRect(WPos origin, Angle direction, float lenFront, float lenBack, float halfWidth)
        : this(origin, direction.ToDirection(), lenFront, lenBack, halfWidth) { }

    public SDRect(WPos from, WPos to, float halfWidth)
        : this(from, (to - from).Normalized(), (to - from).Length(), 0f, halfWidth) { }

    public override float Distance(WPos p)
    {
        var off = p - this.origin;
        var fwd = off.Dot(this.dir);
        var side = off.Dot(this.normal);
        var dFwd = MathF.Max(fwd - this.lenFront, -this.lenBack - fwd);
        var dSide = MathF.Abs(side) - this.halfWidth;

        // max() understates the distance past a corner, so take the real diagonal there
        if (dFwd <= 0f || dSide <= 0f)
            return MathF.Max(dFwd, dSide);
        return MathF.Sqrt((dFwd * dFwd) + (dSide * dSide));
    }

    // only for a unit direction: a longer one scales every projection above, and the rectangle with it
    public override (WPos Center, float Radius)? Bounds()
    {
        if (MathF.Abs(this.dir.LengthSq() - 1f) > 1e-3f || this.lenFront + this.lenBack < 0f || this.halfWidth < 0f)
            return null;
        var halfLength = (this.lenFront + this.lenBack) * 0.5f;
        return (this.origin + (this.dir * ((this.lenFront - this.lenBack) * 0.5f)), MathF.Sqrt((halfLength * halfLength) + (this.halfWidth * this.halfWidth)));
    }
}

/// <summary>
/// Forbids everything except one pathfinding cell at <paramref name="destination"/>: "stand exactly here".
/// Forbids nothing once the player is within <paramref name="tolerance"/>, or it would jitter on the spot.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public sealed class SDPrecisePosition(WPos destination, WDir axis, float mapResolution, WPos currentPosition, float tolerance) : ShapeDistance
{
    private readonly bool satisfied = (currentPosition - destination).LengthSq() <= tolerance * tolerance;
    private readonly SDInvertedRect allowed = new(
        destination,
        axis.LengthSq() > 0f ? axis.Normalized() : new WDir(0f, 1f),
        mapResolution * 0.5f,
        mapResolution * 0.5f,
        mapResolution * 0.5f);

    public override float Distance(WPos p) => this.satisfied ? 1f : this.allowed.Distance(p);
}

/// <summary>Forbids everything outside the union: you must stand in one of the shapes.</summary>
public sealed class SDInvertedUnion(ShapeDistance[] shapes) : ShapeDistance
{
    private readonly SDUnion inner = new(shapes);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

/// <summary>
/// A capsule swept along an arc: every point within <paramref name="tubeRadius"/> of the path a circle
/// traces orbiting <paramref name="orbitCenter"/> from <paramref name="start"/>, as an orbiting AOE covers.
/// A negative <paramref name="angularLength"/> sweeps the other way.
/// </summary>
public sealed class SDArcCapsule : ShapeDistance
{
    private readonly WPos orbitCenter;
    private readonly WPos startCap, endCap;
    private readonly float orbitRadius, tube;
    private readonly Angle from, to;

    public SDArcCapsule(WPos start, WPos orbitCenter, Angle angularLength, float tubeRadius)
    {
        this.orbitCenter = orbitCenter;
        this.tube = tubeRadius;

        var r0 = start - orbitCenter;
        this.orbitRadius = r0.Length();
        var startAngle = Angle.FromDirection(r0);
        var endAngle = startAngle + angularLength;

        // normalize so `from` is the lower bound of the swept range regardless of sweep direction
        (this.from, this.to) = angularLength.Rad >= 0f ? (startAngle, endAngle) : (endAngle, startAngle);

        this.startCap = start;
        this.endCap = orbitCenter + (r0.Rotate(angularLength));
    }

    public SDArcCapsule(WPos start, WDir toOrbitCenter, Angle angularLength, float tubeRadius)
        : this(start, start + toOrbitCenter, angularLength, tubeRadius)
    {
    }

    public override float Distance(WPos p)
    {
        var v = p - this.orbitCenter;
        var d = v.Length();

        // compare against the range's midpoint so the test works across the +/-pi seam
        var mid = (this.from + this.to) * 0.5f;
        var halfSpan = (this.to - this.from).Rad * 0.5f;
        var offset = Angle.FromDirection(v).DistanceToAngle(mid).Rad;

        var toCenterline = MathF.Abs(offset) <= halfSpan
            ? MathF.Abs(d - this.orbitRadius)
            : MathF.Min((p - this.startCap).Length(), (p - this.endCap).Length());

        return toCenterline - this.tube;
    }

    // Round the middle of the arc: no point of an arc spanning s is further from its middle than the chord 2R sin(s/4).
    public override (WPos Center, float Radius)? Bounds()
    {
        if (this.tube < 0f)
            return null;
        var span = (this.to - this.from).Rad;
        if (span >= 2f * MathF.PI)
            return (this.orbitCenter, this.orbitRadius + this.tube);
        var middle = this.orbitCenter + (((this.from + this.to) * 0.5f).ToDirection() * this.orbitRadius);
        return (middle, (2f * this.orbitRadius * MathF.Sin(span * 0.25f)) + this.tube);
    }
}

public sealed class SDCross(WPos origin, Angle rotation, float length, float halfWidth) : ShapeDistance
{
    private readonly SDRect arm1 = new(origin, rotation, length, length, halfWidth);
    private readonly SDRect arm2 = new(origin, rotation + 90f.Degrees(), length, length, halfWidth);

    public override float Distance(WPos p) => MathF.Min(this.arm1.Distance(p), this.arm2.Distance(p));
    public override (WPos Center, float Radius)? Bounds() => length >= 0f && halfWidth >= 0f ? (origin, MathF.Sqrt((length * length) + (halfWidth * halfWidth))) : null;
}

public sealed class SDInvertedCross(WPos origin, Angle rotation, float length, float halfWidth) : ShapeDistance
{
    private readonly SDCross inner = new(origin, rotation, length, halfWidth);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

public sealed class SDInvertedArcCapsule : ShapeDistance
{
    private readonly SDArcCapsule inner;

    public SDInvertedArcCapsule(WPos start, WPos orbitCenter, Angle angularLength, float tubeRadius)
        => this.inner = new SDArcCapsule(start, orbitCenter, angularLength, tubeRadius);

    public SDInvertedArcCapsule(WPos start, WDir toOrbitCenter, Angle angularLength, float tubeRadius)
        => this.inner = new SDArcCapsule(start, toOrbitCenter, angularLength, tubeRadius);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

public sealed class SDInvertedCapsule(WPos origin, WDir direction, float length, float radius) : ShapeDistance
{
    private readonly SDCapsule inner = new(origin, direction, length, radius);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

/// <summary>Forbids everything on the <paramref name="normal"/> side of the line through <paramref name="point"/>.</summary>
public sealed class SDHalfPlane(WPos point, WDir normal) : ShapeDistance
{
    private readonly WDir unit = normal.LengthSq() > 0f ? normal.Normalized() : new WDir(0f, 1f);

    public override float Distance(WPos p) => -(p - point).Dot(this.unit);
}

public sealed class SDInvertedDonutSector(WPos center, float innerRadius, float outerRadius, Angle direction, Angle halfAngle) : ShapeDistance
{
    private readonly SDDonutSector inner = new(center, innerRadius, outerRadius, direction, halfAngle);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

public sealed class SDInvertedRect(WPos origin, WDir direction, float lenFront, float lenBack, float halfWidth) : ShapeDistance
{
    private readonly SDRect inner = new(origin, direction, lenFront, lenBack, halfWidth);
    public SDInvertedRect(WPos origin, Angle direction, float lenFront, float lenBack, float halfWidth) : this(origin, direction.ToDirection(), lenFront, lenBack, halfWidth) { }
    public SDInvertedRect(WPos from, WPos to, float halfWidth) : this(from, (to - from).Normalized(), (to - from).Length(), 0f, halfWidth) { }
    public override float Distance(WPos p) => -this.inner.Distance(p);
}

/// <summary>
/// Exact distance to a circular sector, in yalms: <c>max(radialDistance, angularOffset)</c> has the right sign
/// but mixes yalms with radians, and the clearance margin reads the number.
/// </summary>
public sealed class SDCone(WPos origin, float radius, Angle centerDir, Angle halfAngle) : ShapeDistance
{
    public override float Distance(WPos p) => SectorDistance.Signed(p, origin, 0f, radius, centerDir, halfAngle);
    public override (WPos Center, float Radius)? Bounds() => radius >= 0f ? (origin, radius) : null;
}

/// <summary>Distance to an annular sector: between two radii and within ±halfAngle of a direction.</summary>
public sealed class SDDonutSector(WPos origin, float innerRadius, float outerRadius, Angle centerDir, Angle halfAngle) : ShapeDistance
{
    public override float Distance(WPos p) => SectorDistance.Signed(p, origin, innerRadius, outerRadius, centerDir, halfAngle);
    public override (WPos Center, float Radius)? Bounds() => innerRadius >= 0f && outerRadius >= 0f ? (origin, MathF.Max(innerRadius, outerRadius)) : null;
}

/// <summary>Shared exact geometry for sectors and annular sectors.</summary>
internal static class SectorDistance
{
    public static float Signed(WPos p, WPos origin, float inner, float outer, Angle centerDir, Angle halfAngle)
    {
        var h = MathF.Abs(halfAngle.Rad);
        var off = p - origin;
        var d = off.Length();

        // a half-angle of pi or more is the full ring: the two radial edges have collapsed onto each other
        if (h >= MathF.PI - 1e-4f)
            return inner > 0f ? MathF.Max(inner - d, d - outer) : d - outer;

        var a = d > 1e-5f ? MathF.Abs((Angle.FromDirection(off) - centerDir).Normalized().Rad) : 0f;
        var withinArc = a <= h;

        var u1 = (centerDir + new Angle(h)).ToDirection();
        var u2 = (centerDir - new Angle(h)).ToDirection();
        var edge = MathF.Min(
            ToSegment(p, origin + (u1 * inner), origin + (u1 * outer)),
            ToSegment(p, origin + (u2 * inner), origin + (u2 * outer)));

        if (withinArc && d >= inner && d <= outer)
            return -Min3(outer - d, d - inner, edge);           // inside: nearest way out

        if (!withinArc)
            return edge;                                        // in the missing wedge: only the edges are near

        return MathF.Min(d > outer ? d - outer : inner - d, edge);
    }

    private static float Min3(float a, float b, float c) => MathF.Min(a, MathF.Min(b, c));

    private static float ToSegment(WPos p, WPos a, WPos b)
    {
        var ab = b - a;
        var lenSq = ab.LengthSq();
        var t = lenSq > 1e-6f ? Math.Clamp((p - a).Dot(ab) / lenSq, 0f, 1f) : 0f;
        return (p - (a + (ab * t))).Length();
    }
}

public sealed class SDInvertedCone(WPos origin, float radius, Angle centerDir, Angle halfAngle) : ShapeDistance
{
    private readonly SDCone inner = new(origin, radius, centerDir, halfAngle);
    public override float Distance(WPos p) => -this.inner.Distance(p);
}

public sealed class SDCapsule : ShapeDistance
{
    private readonly WPos a, b;
    private readonly float radius;

    public SDCapsule(WPos origin, WDir direction, float length, float radius)
    {
        this.a = origin;
        this.b = origin + direction.Normalized() * length;
        this.radius = radius;
    }

    public SDCapsule(WPos origin, Angle direction, float length, float radius) : this(origin, direction.ToDirection(), length, radius) { }

    public override float Distance(WPos p)
    {
        var ab = this.b - this.a;
        var t = ab.LengthSq() > 0f ? Math.Clamp((p - this.a).Dot(ab) / ab.LengthSq(), 0f, 1f) : 0f;
        return (p - (this.a + ab * t)).Length() - this.radius;
    }

    public override (WPos Center, float Radius)? Bounds() => (this.a + ((this.b - this.a) * 0.5f), ((this.b - this.a).Length() * 0.5f) + this.radius);
}

public sealed class SDIntersection(ShapeDistance[] zones) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var d = float.MinValue;
        foreach (var z in zones)
            d = MathF.Max(d, z.Distance(p));
        return d;
    }

    // inside all of them, so inside the tightest one any of them can name
    public override (WPos Center, float Radius)? Bounds()
    {
        (WPos Center, float Radius)? best = null;
        foreach (var z in zones)
            if (z.Bounds() is { } b && (best == null || b.Radius < best.Value.Radius))
                best = b;
        return best;
    }
}

public sealed class SDUnion(ShapeDistance[] zones) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var d = float.MaxValue;
        foreach (var z in zones)
            d = MathF.Min(d, z.Distance(p));
        return d;
    }

    // inside one of them, so inside a circle round all of them -- and only if every one of them can say
    public override (WPos Center, float Radius)? Bounds()
    {
        (WPos Center, float Radius)? all = null;
        foreach (var z in zones)
        {
            if (z.Bounds() is not { } b)
                return null;
            all = all is { } a ? Enclose(a, b) : b;
        }
        return all;
    }
}

/// <summary>Forbids everything outside the union of the given zones (you must stay within one of them).</summary>
public sealed class SDOutsideOfUnion(ShapeDistance[] zones) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var d = float.MaxValue;
        foreach (var z in zones)
            d = MathF.Min(d, z.Distance(p));
        return -d;
    }
}

public sealed class SDInverted(ShapeDistance inner) : ShapeDistance
{
    public override float Distance(WPos p) => -inner.Distance(p);
}

/// <summary>Wraps an <see cref="AOEShape"/> as inside or out (±1), for shapes with no distance formula.</summary>
public sealed class SDShapeCheck(AOEShape shape, WPos origin, Angle rotation) : ShapeDistance
{
    public override float Distance(WPos p) => shape.Check(p, origin, rotation) ? -1f : 1f;
}

/// <summary>
/// A yes/no answer, not a distance: a knockback guard returns 0 or -1 for fatal ground and 1 for safe. No margin can
/// be read off it, so the solver only counts the inside (<see cref="AIHints.Touches"/>). The guards build their own
/// margin in, as in BossmodReborn: a 39y check for a 40y push.
/// </summary>
public abstract class SDYesNo : ShapeDistance;

// Knockback-resolution SDFs live in Automation/Knockback/, ported from BossmodReborn.

/// <summary>
/// Forbids standing anywhere a fixed-direction knockback would push you out of an axis-aligned box.
/// The direction carries the distance: it is not normalised.
/// </summary>
public sealed class SDKnockbackInAABBRectFixedDirection(WPos center, WDir direction, float halfWidth, float halfHeight) : SDYesNo
{
    public override float Distance(WPos p)
    {
        return (p + direction).InRect(center, halfWidth, halfHeight) ? 1f : -1f;
    }
}

/// <summary>Same, for a square arena that may be rotated off the axes.</summary>
public sealed class SDKnockbackInSquareFixedDirection(WPos center, WDir direction, float halfWidth, Angle rotation) : SDYesNo
{
    private readonly WDir axis = rotation.ToDirection();

    public override float Distance(WPos p) => (p + direction).InSquare(center, halfWidth, this.axis) ? 1f : -1f;
}

/// <summary>
/// The AABB knockback check, plus voidzones you must also not land in. Only the first
/// <paramref name="length"/> entries of <paramref name="origins"/> are live.
/// </summary>
public sealed class SDKnockbackInAABBRectFixedDirectionPlusAOECircles(
    WPos center, WDir direction, float halfWidth, float halfHeight, WPos[] origins, float radius, int length) : SDYesNo
{
    public override float Distance(WPos p)
    {
        var landing = p + direction;
        if (!landing.InRect(center, halfWidth, halfHeight))
            return -1f;

        for (var i = 0; i < length; ++i)
            if ((landing - origins[i]).LengthSq() <= radius * radius)
                return -1f;

        return 1f;
    }
}

/// <summary>
/// Forbids standing where a fixed-direction knockback would NOT be stopped by a wall. Only the first
/// <paramref name="length"/> entries of <paramref name="safeWalls"/> are live.
/// </summary>
public sealed class SDKnockbackFixedDirectionAgainstSafewalls(
    WDir direction, Components.GenericKnockback.SafeWall[] safeWalls, float distance, int length) : SDYesNo
{
    public override float Distance(WPos p)
    {
        for (var i = 0; i < length; ++i)
        {
            var w = safeWalls[i];
            if (Intersect.RaySegment(p, direction, w.Vertex1, w.Vertex2) < distance)
                return 1f;
        }

        return -1f;
    }
}

/// <summary>
/// Distance to an arbitrary polygon with holes. Ported from BossmodReborn (BSD-3).
/// Inside the polygon it answers 0, not a depth: the edge grid holds no edges deep inside.
/// </summary>
public readonly struct SDPolygonWithHolesBase
{
    private readonly RelSimplifiedComplexPolygon polygon;
    private readonly float originX, originZ;
    private readonly Edge[] edges;
    private readonly SpatialIndex index;

    public SDPolygonWithHolesBase(WPos origin, RelSimplifiedComplexPolygon polygon)
    {
        this.originX = origin.X;
        this.originZ = origin.Z;
        this.polygon = polygon;

        var parts = polygon.Parts;
        var vertsCount = 0;
        for (var i = 0; i < parts.Count; ++i)
            vertsCount += parts[i].Vertices.Count;

        this.edges = new Edge[vertsCount];
        var at = 0;
        for (var i = 0; i < parts.Count; ++i)
        {
            var part = parts[i];
            at = AppendEdges(this.edges, at, part.Exterior, origin);
            for (var j = 0; j < part.HoleStarts.Count; ++j)
                at = AppendEdges(this.edges, at, part.Interior(j), origin);
        }

        this.index = new SpatialIndex(this.edges);

        static int AppendEdges(Edge[] dst, int index, ReadOnlySpan<WDir> vertices, WPos origin)
        {
            if (vertices.Length == 0)
                return index;

            var prev = vertices[^1];
            for (var i = 0; i < vertices.Length; ++i)
            {
                var curr = vertices[i];
                dst[index++] = new Edge(origin.X + prev.X, origin.Z + prev.Z, curr.X - prev.X, curr.Z - prev.Z);
                prev = curr;
            }

            return index;
        }
    }

    public readonly bool Contains(WPos p) => this.polygon.Contains(new WDir(p.X - this.originX, p.Z - this.originZ));

    /// <summary>Distance to the boundary from outside; 0 anywhere inside.</summary>
    public readonly float Distance(WPos p) => this.Contains(p) ? 0f : this.EdgeDistance(p);

    /// <summary>Distance to the boundary from inside; 0 anywhere outside.</summary>
    public readonly float DistanceInverted(WPos p) => this.Contains(p) ? this.EdgeDistance(p) : 0f;

    private readonly float EdgeDistance(WPos p)
    {
        var best = float.MaxValue;
        var near = this.index.Query(p.X, p.Z);
        for (var i = 0; i < near.Length; ++i)
        {
            ref readonly var e = ref this.edges[near[i]];
            var t = Math.Clamp((((p.X - e.Ax) * e.Dx) + ((p.Z - e.Ay) * e.Dy)) * e.InvLengthSq, 0f, 1f);
            var dx = p.X - (e.Ax + (t * e.Dx));
            var dz = p.Z - (e.Ay + (t * e.Dy));
            best = Math.Min(best, (dx * dx) + (dz * dz));
        }

        // no edges in this cell: too far from the boundary for the grid to say, so report "far"
        return best == float.MaxValue ? 1000f : MathF.Sqrt(best);
    }
}

public sealed class SDPolygonWithHoles(SDPolygonWithHolesBase core) : ShapeDistance
{
    public override float Distance(WPos p) => core.Contains(p) ? -1f : core.Distance(p);
}

public sealed class SDInvertedPolygonWithHoles(SDPolygonWithHolesBase core) : ShapeDistance
{
    public override float Distance(WPos p) => core.Contains(p) ? core.DistanceInverted(p) : -1f;
}

/// <summary>Forbids everything outside a complex polygon, tested by containment only.</summary>
public sealed class SDComplexPolygonInvertedContains(RelSimplifiedComplexPolygon polygon, WPos center) : ShapeDistance
{
    public override float Distance(WPos p) => polygon.Contains(p - center) ? 1f : -1f;
}

// More of BossmodReborn's knockback-survival shapes. BMR answers 0f or 1f; forbidden is negative here, so these
// answer -1f or +1f.

/// <summary>Forbids ground from which a knockback away from an origin would leave an axis-aligned box.</summary>
public sealed class SDKnockbackInAABBRectAwayFromOrigin(WPos center, WPos origin, float distance, float halfWidth, float halfHeight) : SDYesNo
{
    public override float Distance(WPos p)
    {
        return (p + (distance * (p - origin).Normalized())).InRect(center, halfWidth, halfHeight) ? 1f : -1f;
    }
}

/// <summary>
/// A knockback that pushes north or south depending on which side of the arena centre you stand.
/// Forbids ground from which that push leaves the box.
/// </summary>
public sealed class SDKnockbackInAABBRectLeftRightAlongZAxis(WPos center, float distance, float halfWidth, float halfHeight) : SDYesNo
{
    public override float Distance(WPos p)
    {
        return (p + new WDir(0f, p.Z > center.Z ? distance : -distance)).InRect(center, halfWidth, halfHeight) ? 1f : -1f;
    }
}

/// <summary>
/// BossmodReborn's X-axis twin of <see cref="SDKnockbackInAABBRectLeftRightAlongZAxis"/>, ported as it is written
/// there: the side is chosen by Z and the push runs along X.
/// </summary>
public sealed class SDKnockbackInAABBRectLeftRightAlongXAxis(WPos center, float distance, float halfWidth, float halfHeight) : SDYesNo
{
    public override float Distance(WPos p)
    {
        return (p + new WDir(p.Z > center.Z ? distance : -distance, 0f)).InRect(center, halfWidth, halfHeight) ? 1f : -1f;
    }
}

/// <summary>The same, with rectangular AOEs you must also not be pushed into.</summary>
public sealed class SDKnockbackInAABBRectLeftRightAlongZAxisPlusAOERects(
    WPos center, float distance, float halfWidth, float halfHeight,
    (WPos Origin, WDir Direction)[] aoes, float lengthFront, float rectHalfWidth, int length) : SDYesNo
{
    public override float Distance(WPos p)
    {
        var landing = p + new WDir(0f, p.Z > center.Z ? distance : -distance);
        if (!landing.InRect(center, halfWidth, halfHeight))
            return -1f;

        for (var i = 0; i < length; ++i)
            if (landing.InRect(aoes[i].Origin, aoes[i].Direction, lengthFront, 0f, rectHalfWidth))
                return -1f;

        return 1f;
    }
}

/// <summary>
/// A fixed-direction knockback stopped by walls, where the spot you are stopped at must also not be inside
/// a rectangular AOE.
/// </summary>
public sealed class SDKnockbackFixedDirectionAgainstSafewallsPlusRectAOE(
    WDir direction, Components.GenericKnockback.SafeWall[] safeWalls, float distance, int length,
    WPos rectOrigin, WDir rectDirection, float lengthFront, float halfWidth) : SDYesNo
{
    public override float Distance(WPos p)
    {
        for (var i = 0; i < length; ++i)
        {
            var w = safeWalls[i];
            var hit = Intersect.RaySegment(p, direction, w.Vertex1, w.Vertex2);
            if (hit < distance)
            {
                // stopped by this wall -- safe only if the stopping point is clear of the AOE
                return (p + (hit * direction)).InRect(rectOrigin, rectDirection, lengthFront, 0f, halfWidth) ? -1f : 1f;
            }
        }

        return -1f; // no wall stops the push
    }
}

/// <summary>A real signed distance to a triangle, in yalms. Either winding gives the same answer.</summary>
public sealed class SDTri : ShapeDistance
{
    private readonly WDir n1, n2, n3;
    private readonly WPos a, b, c;

    public SDTri(WPos origin, RelTriangle triangle)
    {
        var ab = triangle.B - triangle.A;
        var bc = triangle.C - triangle.B;
        var ca = triangle.A - triangle.C;
        this.n1 = ab.OrthoL().Normalized();
        this.n2 = bc.OrthoL().Normalized();
        this.n3 = ca.OrthoL().Normalized();
        if (ab.Cross(bc) < 0f)
        {
            this.n1 = -this.n1;
            this.n2 = -this.n2;
            this.n3 = -this.n3;
        }

        this.a = origin + triangle.A;
        this.b = origin + triangle.B;
        this.c = origin + triangle.C;
    }

    public override float Distance(WPos p)
    {
        var d1 = this.n1.Dot(p - this.a);
        var d2 = this.n2.Dot(p - this.b);
        var d3 = this.n3.Dot(p - this.c);
        return Math.Max(Math.Max(d1, d2), d3);
    }
}

public sealed class SDInvertedTri : ShapeDistance
{
    private readonly SDTri inner;

    public SDInvertedTri(WPos origin, RelTriangle triangle) => this.inner = new SDTri(origin, triangle);

    public override float Distance(WPos p) => -this.inner.Distance(p);
}

/// <summary>
/// A pull toward an origin. The whole path is tested against the square tile, since a tile merely crossed still
/// kills; the voidzone circles are tested at the landing point.
/// </summary>
public sealed class SDKnockbackTowardsOriginPlusAOECirclesPlusAABBSquareIntersection(
    WPos center, float distance, WPos[] aoes, float radius, WPos centerTile, float tileHalfWidth, int length) : SDYesNo
{
    public override float Distance(WPos p)
    {
        var offset = p - center;
        var len = offset.Length();
        var travel = len > distance ? distance : len;
        var dir = len > 0f ? -offset / len : default;
        var landing = p + (travel * dir);

        for (var i = 0; i < length; ++i)
            if ((landing - aoes[i]).LengthSq() <= radius * radius)
                return -1f;

        return Intersect.RayAABB(centerTile - center, dir, tileHalfWidth, tileHalfWidth) <= travel ? -1f : 1f;
    }
}

/// <summary>
/// Knockbacks aimed out of rectangles, where the only safe landing is inside a donut's hole. Ground no knockback
/// reaches is forbidden too: the mechanic is survived by being pushed.
/// </summary>
public sealed class SDKnockbackWithWallsAwayFromOriginMultiAimIntoDonuts(
    (WPos Origin, WDir Direction)[] knockbacks, int lengthKnockbacks, float rectLengthFront, float rectHalfWidth,
    float distance, WPos[] donutOrigins, float donutInnerRadius, int lengthDonuts) : SDYesNo
{
    public override float Distance(WPos p)
    {
        for (var i = 0; i < lengthKnockbacks; ++i)
        {
            var kb = knockbacks[i];
            if (!p.InRect(kb.Origin, kb.Direction, rectLengthFront, 0f, rectHalfWidth))
                continue;

            var landing = p + (distance * (kb.Origin - p).Normalized());
            for (var j = 0; j < lengthDonuts; ++j)
                if ((landing - donutOrigins[j]).LengthSq() <= donutInnerRadius * donutInnerRadius)
                    return 1f; // thrown into a hole -- the safe outcome

            return -1f;
        }

        return -1f; // no knockback reaches here, so nothing saves you either
    }
}

/// <summary>
/// A real signed distance to a convex polygon, given its vertices in order. <paramref name="cw"/> states the
/// winding; the wrong one inverts the shape.
/// </summary>
public sealed class SDConvexPolygon : ShapeDistance
{
    private readonly (WPos A, WPos B)[] edges;
    private readonly bool cw;

    public SDConvexPolygon((WPos, WPos)[] edges, bool cw)
    {
        this.edges = edges;
        this.cw = cw;
    }

    public SDConvexPolygon(ReadOnlySpan<WPos> vertices, bool cw)
    {
        this.edges = new (WPos, WPos)[vertices.Length];
        for (var i = 0; i < vertices.Length; ++i)
            this.edges[i] = (vertices[i], vertices[(i + 1) % vertices.Length]);
        this.cw = cw;
    }

    public override float Distance(WPos p)
    {
        var best = float.MaxValue;
        var inside = true;
        for (var i = 0; i < this.edges.Length; ++i)
        {
            var (a, b) = this.edges[i];
            var ab = b - a;
            var ap = p - a;
            var d = ((ab.X * ap.Z) - (ab.Z * ap.X)) / ab.Length();
            if ((this.cw && d > 0f) || (!this.cw && d < 0f))
                inside = false;
            best = Math.Min(best, Math.Abs(d));
        }

        return inside ? -best : best;
    }
}

/// <summary>
/// The floor of T01 Caduceus: thirteen platforms at different heights. Everything off a platform is forbidden,
/// and each high edge too while the player is below the platform it leads to, hence the actor's Y.
/// </summary>
public sealed class SDBlockedAreaT01Caduceus(
    ShapeDistance[] platformShapes, (int Lower, int Upper)[] highEdges, ShapeDistance[] highEdgeShapes,
    float actorY, float[] platformHeights) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var res = float.MaxValue;
        for (var i = 0; i < platformShapes.Length; ++i)
            res = Math.Min(res, platformShapes[i].Distance(p));

        res = -res; // off a platform is forbidden, so the union inverts

        for (var i = 0; i < highEdges.Length && i < highEdgeShapes.Length; ++i)
        {
            var e = highEdges[i];
            if (actorY + 0.1f < platformHeights[e.Upper])
                res = Math.Min(res, highEdgeShapes[i].Distance(p));
        }

        return res;
    }
}

/// <summary>
/// An inverted union (you must be inside one of the zones) with a constant added: a positive offset pulls the
/// safe boundary inward, so the dodge stops short of the true edge.
/// </summary>
public sealed class SDInvertedUnionOffset(ShapeDistance[] zones, float offset) : ShapeDistance
{
    public override float Distance(WPos p)
    {
        var min = float.MaxValue;
        for (var i = 0; i < zones.Length; ++i)
            min = Math.Min(min, zones[i].Distance(p));
        return -min + offset;
    }
}
