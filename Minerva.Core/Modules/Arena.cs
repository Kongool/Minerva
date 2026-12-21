namespace Minerva;

/// <summary>The radar's drawing surface, in world coordinates. Abstract so modules run and test without a renderer.</summary>
public abstract class Arena
{
    /// <summary>
    /// Draw what follows on one floor, for BossmodReborn parity; dispose to leave it. A no-op without floors.
    /// <inheritdoc cref="ModuleComponent.ArenaProjectionLayer"/>
    /// </summary>
    public IDisposable WorldProjectionLayer(int? layer, bool? restrictToLayer) => NoFloor.Instance;

    private sealed class NoFloor : IDisposable
    {
        public static readonly NoFloor Instance = new();
        public void Dispose() { }
    }

    public WPos Center;
    public ArenaBounds Bounds = new ArenaBoundsCircle(20f);

    public abstract void ZoneShape(AOEShape shape, WPos origin, Angle rotation, uint color);

    public abstract void OutlineShape(AOEShape shape, WPos origin, Angle rotation, uint color, float thickness = 1f);

    public abstract void AddCircle(WPos center, float radius, uint color, float thickness = 1f);
    public abstract void AddCircleFilled(WPos center, float radius, uint color);
    public abstract void AddLine(WPos a, WPos b, uint color, float thickness = 1f);

    /// <summary>Text at a world position. A renderer that cannot draw text leaves this empty.</summary>
    public virtual void TextWorld(WPos center, string text, uint color, float fontSize = 17f, uint outlineColor = 0u, float outlineWidth = 0f)
    {
    }

    /// <summary>One glyph in the icon font, centred on a world position. A renderer without that font leaves this empty.</summary>
    public virtual void IconWorld(WPos center, char glyph, uint color, float fontSize = 17f)
    {
    }

    /// <summary>A line in the default danger colour, as ported draw code spells it.</summary>
    public void AddLine(WPos a, WPos b) => this.AddLine(a, b, Colors.Danger);

    /// <summary>Draw an actor as a facing arrow of the given radius.</summary>
    public abstract void ActorMarker(WPos pos, Angle rotation, float radius, uint color);

    /// <summary>An eye glyph on a gaze source; a renderer without one draws a ring.</summary>
    public virtual void Eye(WPos pos, float radius, uint color) => this.AddCircle(pos, radius, color, 2f);

    /// <summary>
    /// Where a world position lands on screen, for glyphs that must not scale with the zoom. A headless renderer
    /// returns the world position.
    /// </summary>
    public virtual Vector2 WorldPositionToScreenPosition(WPos p) => new(p.X, p.Z);

    public abstract void DrawBoundary();

    /// <summary>
    /// Skips dead and untargetable actors by default, as BossmodReborn does: a dead add keeps its object for
    /// seconds (Double Trouble's Entanglement adds).
    /// </summary>
    public void Actor(Actor? actor, uint color = default, bool allowDeadAndUntargetable = false)
    {
        if (actor != null && (allowDeadAndUntargetable || (!actor.IsDeadOrDestroyed && actor.IsTargetable)))
            this.ActorMarker(actor.Position, actor.Rotation, actor.HitboxRadius, color == default ? Colors.Enemy : color);
    }

    /// <summary>A marker for something that is not an actor: a mirror, a remembered spot.</summary>
    public void Actor(WPos position, Angle rotation, uint color = default)
        => this.ActorMarker(position, rotation, 1f, color == default ? Colors.Enemy : color);

    public void Actors(IEnumerable<Actor> actors, uint color = default, bool allowDeadAndUntargetable = false)
    {
        foreach (var a in actors)
            this.Actor(a, color, allowDeadAndUntargetable);
    }

    public void Actors(ModuleBase module, uint[] oids, uint color = default, bool allowDeadAndUntargetable = false)
        => this.Actors(module.Enemies(oids), color, allowDeadAndUntargetable);

    public bool InBounds(WPos p) => this.Bounds.Contains(this.Center, p);

    /// <summary>Distance from <paramref name="origin"/> along <paramref name="dir"/> to the boundary.</summary>
    public float IntersectRayBounds(WPos origin, WDir dir) => this.Bounds.IntersectRay(this.Center, origin, dir);

    /// <summary>A marker where a forced march or knockback would put the actor, clamped to the boundary.</summary>
    public void ActorProjected(WPos from, WPos to, Angle rotation, uint color)
    {
        if (this.InBounds(to))
        {
            this.ActorMarker(to, rotation, 0.5f, color);
            return;
        }
        var dir = to - from;
        var len = dir.Length();
        if (len <= 0f)
            return;
        var t = this.IntersectRayBounds(from, dir / len);
        this.ActorMarker(from + Math.Min(t, len) * (dir / len), rotation, 0.5f, color);
    }

    public void ActorsInBounds(IEnumerable<Actor> actors, uint color = default)
    {
        foreach (var a in actors)
            if (this.InBounds(a.Position))
                this.Actor(a, color);
    }

    public void ActorsInBounds(ModuleBase module, uint[] oids, uint color = default)
        => this.ActorsInBounds(module.Enemies(oids), color);

    // Paths are stroked with AddLine so every renderer gets them. The buffer is reused: this runs per party
    // member per frame.

    private readonly List<WPos> path = [];

    public void PathLineTo(WPos p) => this.path.Add(p);

    /// <summary>Angles in radians.</summary>
    public void PathArcTo(WPos center, float radius, float angleFrom, float angleTo)
    {
        var span = angleTo - angleFrom;
        var segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(span) * 8f), 2, 96);
        for (var i = 0; i <= segments; ++i)
        {
            var a = angleFrom + (span * i / segments);
            this.path.Add(center + (radius * new Angle(a).ToDirection()));
        }
    }

    /// <summary>Draws the path and clears it, even when there is nothing to draw.</summary>
    public void PathStroke(bool closed, uint color, float thickness = 1f)
    {
        for (var i = 1; i < this.path.Count; ++i)
            this.AddLine(this.path[i - 1], this.path[i], color, thickness);
        if (closed && this.path.Count > 2)
            this.AddLine(this.path[^1], this.path[0], color, thickness);
        this.path.Clear();
    }

    /// <summary>Outline a closed polygon.</summary>
    public void AddPolygon(IEnumerable<WPos> points, uint color, float thickness = 1f)
    {
        foreach (var p in points)
            this.path.Add(p);
        this.PathStroke(true, color, thickness);
    }

    /// <summary>The default only outlines; a renderer with a fill overrides it.</summary>
    public virtual void AddTriangleFilled(WPos a, WPos b, WPos c, uint color)
    {
        this.AddLine(a, b, color);
        this.AddLine(b, c, color);
        this.AddLine(c, a, color);
    }

    public void ZoneTri(WPos a, WPos b, WPos c, uint color)
        => this.AddTriangleFilled(a, b, c, color == default ? Colors.AOE : color);

    /// <summary>Fill an isosceles triangle from its apex, given height and half-base as vectors.</summary>
    public void ZoneIsoscelesTri(WPos apex, WDir height, WDir halfBase, uint color)
        => this.AddTriangleFilled(apex, apex + height + halfBase, apex + height - halfBase, color == default ? Colors.AOE : color);

    /// <summary>The same, described the way a cone is: a direction, a half-angle and a height.</summary>
    public void ZoneIsoscelesTri(WPos apex, Angle direction, Angle halfAngle, float height, uint color)
    {
        var dir = direction.ToDirection();
        var h = height * dir;
        var halfBase = height * halfAngle.Tan() * dir.OrthoL();
        this.ZoneIsoscelesTri(apex, h, halfBase, color);
    }

    public void ZoneCircleOutline(WPos center, float radius, uint color = default, float thickness = 1f)
        => this.AddCircle(center, radius, color == default ? Colors.Safe : color, thickness);

    /// <summary>BossmodReborn's name for the outline that skips arena clipping; Minerva's drawing never clips.</summary>
    public void ZoneCircleOutlineUnclipped(WPos center, float radius, uint color = default, float thickness = 1f)
        => this.ZoneCircleOutline(center, radius, color, thickness);

    // BossmodReborn's filled zones. They take a colour because modules use them for safe spots and towers.

    public void ZoneCircle(WPos center, float radius, uint color)
        => this.ZoneShape(new AOEShapeCircle(radius), center, default, color);

    public void ZoneDonut(WPos center, float innerRadius, float outerRadius, uint color)
        => this.ZoneShape(new AOEShapeDonut(innerRadius, outerRadius), center, default, color);

    public void ZoneCone(WPos center, float innerRadius, float outerRadius, Angle centerDirection, Angle halfAngle, uint color)
        => this.ZoneShape(
            innerRadius > 0f ? new AOEShapeDonutSector(innerRadius, outerRadius, halfAngle) : new AOEShapeCone(outerRadius, halfAngle),
            center, centerDirection, color);

    public void ZoneRect(WPos origin, Angle direction, float lenFront, float lenBack, float halfWidth, uint color)
        => this.ZoneShape(new AOEShapeRect(lenFront, halfWidth, lenBack), origin, direction, color);

    public void ZoneRect(WPos origin, WDir direction, float lenFront, float lenBack, float halfWidth, uint color)
        => this.ZoneRect(origin, direction.ToAngle(), lenFront, lenBack, halfWidth, color);

    /// <summary>A rectangle spanning two points — the shape a line between two markers sweeps.</summary>
    public void ZoneRect(WPos start, WPos end, float halfWidth, uint color)
    {
        var delta = end - start;
        this.ZoneRect(start, delta.ToAngle(), delta.Length(), 0f, halfWidth, color);
    }

    /// <summary>Outline a rectangle.</summary>
    public void AddRect(WPos origin, WDir direction, float lenFront, float lenBack, float halfWidth, uint color = default, float thickness = 1f)
    {
        var side = direction.OrthoR() * halfWidth;
        var front = origin + direction * lenFront;
        var back = origin - direction * lenBack;
        var c = color == default ? Colors.Safe : color;
        this.AddLine(front + side, front - side, c, thickness);
        this.AddLine(back + side, back - side, c, thickness);
        this.AddLine(front + side, back + side, c, thickness);
        this.AddLine(front - side, back - side, c, thickness);
    }

    public void ZoneConeOutline(WPos center, float innerRadius, float outerRadius, Angle centerDirection, Angle halfAngle, uint color = default, float thickness = 1f)
        => this.OutlineShape(
            innerRadius > 0f ? new AOEShapeDonutSector(innerRadius, outerRadius, halfAngle) : new AOEShapeCone(outerRadius, halfAngle),
            center, centerDirection, color == default ? Colors.Safe : color, thickness);

    public void ActorInsideBounds(WPos position, Angle rotation, uint color = default)
    {
        if (this.InBounds(position))
            this.ActorMarker(position, rotation, 1f, color == default ? Colors.Enemy : color);
    }

    /// <summary>A marker for an actor that has left the floor, drawn where asked whether or not that is in bounds.</summary>
    public void ActorOutsideBounds(WPos position, Angle rotation, uint color = default)
        => this.ActorMarker(position, rotation, 1f, color == default ? Colors.Enemy : color);

    public WPos ClampToBounds(WPos position)
    {
        if (this.InBounds(position))
            return position;
        var delta = position - this.Center;
        var dist = delta.Length();
        if (dist < 1e-4f)
            return position;
        var dir = delta / dist;
        return this.Center + dir * MathF.Min(dist, this.IntersectRayBounds(this.Center, dir));
    }
}
