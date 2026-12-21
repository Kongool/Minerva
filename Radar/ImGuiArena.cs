using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Minerva;

namespace Minerva.Radar;

/// <summary>
/// ImGui-backed <see cref="Arena"/>: maps world (XZ) coordinates to a square canvas. Filled zones come from
/// <see cref="ZoneMeshes"/>, already cut to the field.
/// </summary>
public sealed unsafe class ImGuiArena : Arena
{
    private ImDrawListPtr draw;
    private Vector2 screenCenter;
    private Vector2 canvasTopLeft;
    private Vector2 canvasSize;
    private float scale = 1f;

    /// <summary>
    /// Cut AOE fills off at the arena edge by geometry rather than by painting over them: on a transparent window a
    /// painted mask only dims the overspill.
    /// </summary>
    public bool ClipZones = true;

    private readonly ZoneMeshes meshes = new();

    /// <summary>
    /// Screen rotation in radians about the arena centre; 0 is north-up, <c>player.Rotation.Rad + π</c> puts the
    /// player's facing up.
    /// </summary>
    public float Rotation;

    // the rotation's sine and cosine, kept per value
    private float rotationFor = float.NaN;
    private float rotSin;
    private float rotCos = 1f;

    // screen points for one polyline, reused
    private Vector2[] points = new Vector2[128];

    private bool clipPushed;

    /// <summary>
    /// Start a drawing pass. <paramref name="clip"/> confines it to the canvas until <see cref="End"/>, so a shape
    /// larger than the arena (Pallmagia's Dark II) does not paint over the toolbar; pass <c>false</c> for a pass
    /// that only reads coordinates.
    /// </summary>
    public void Begin(Vector2 canvasTopLeft, Vector2 canvasSize, float margin = 14f, bool clip = true)
    {
        this.End(); // a caller that missed its End must not leave the clip stack unbalanced
        this.draw = ImGui.GetWindowDrawList();
        this.screenCenter = canvasTopLeft + canvasSize * 0.5f;
        this.canvasTopLeft = canvasTopLeft;
        this.canvasSize = canvasSize;
        var half = MathF.Min(canvasSize.X, canvasSize.Y) * 0.5f - margin;
        this.scale = this.Bounds.Extent > 0f ? half / this.Bounds.Extent : 1f;
        this.meshes.BeginFrame(ImGui.GetFrameCount(), this.Center, this.Bounds, this.ClipZones);
        if (clip)
        {
            this.draw.PushClipRect(canvasTopLeft, canvasTopLeft + canvasSize, true);
            this.clipPushed = true;
        }
    }

    /// <summary>Safe to call when no clip is held.</summary>
    public void End()
    {
        if (!this.clipPushed)
            return;
        this.clipPushed = false;
        this.draw.PopClipRect();
    }

    private Vector2 W2S(WPos p) => this.R2S(p - this.Center);

    /// <summary>An offset from the arena centre to a screen pixel.</summary>
    private Vector2 R2S(WDir o)
    {
        var x = o.X;
        var z = o.Z;
        if (this.Rotation != 0f)
        {
            if (this.Rotation != this.rotationFor)
            {
                (this.rotSin, this.rotCos) = MathF.SinCos(this.Rotation);
                this.rotationFor = this.Rotation;
            }
            (x, z) = (x * this.rotCos - z * this.rotSin, x * this.rotSin + z * this.rotCos);
        }
        return this.screenCenter + new Vector2(x, z) * this.scale; // +Z (south) => +Y (down)
    }

    public WPos ScreenToWorld(Vector2 screen)
    {
        var o = (screen - this.screenCenter) / this.scale;
        var x = o.X;
        var z = o.Y;
        if (this.Rotation != 0f)
        {
            var (sin, cos) = MathF.SinCos(this.Rotation);
            (x, z) = (x * cos + z * sin, -x * sin + z * cos); // transpose = inverse rotation
        }
        return new WPos(this.Center.X + x, this.Center.Z + z);
    }

    public override void ZoneShape(AOEShape shape, WPos origin, Angle rotation, uint color)
    {
        // Zero means no colour was named: drawn as given it is a transparent fill with an opaque black outline.
        if (color == 0u)
            color = Colors.AOE;

        // A custom shape's contour loops, filled one by one, would paint its holes too (Moko the Restless's band
        // outside a shrinking floor), so the mesh is built from its combined polygon.
        this.DrawMesh(this.meshes.Get(shape, origin, rotation), color, outline: true);
    }

    public override void OutlineShape(AOEShape shape, WPos origin, Angle rotation, uint color, float thickness = 1f)
    {
        if (color == 0u)
            color = Colors.Danger;

        switch (shape)
        {
            case AOEShapeCircle c:
                this.draw.AddCircle(this.W2S(origin), c.Radius * this.scale, color, 48, thickness);
                return;
            case AOEShapeDonut d:
                // two circles: its contour is one loop with a seam, and stroked whole it draws a spoke at east
                this.draw.AddCircle(this.W2S(origin), d.OuterRadius * this.scale, color, 48, thickness);
                this.draw.AddCircle(this.W2S(origin), d.InnerRadius * this.scale, color, 48, thickness);
                return;
            case AOEShapeCustom custom:
                var delta = custom.PolygonOrigin - this.Center;
                foreach (var part in custom.Polygon.Parts)
                {
                    this.PolylineRel(part.Exterior, delta, color, thickness, closed: true);
                    for (var h = 0; h < part.HoleStarts.Count; ++h)
                        this.PolylineRel(part.Interior(h), delta, color, thickness, closed: true);
                }
                return;
        }
        foreach (var loop in shape.Contours(origin, rotation))
            this.Polyline(loop, color, thickness, closed: true);
    }

    public override void AddCircle(WPos center, float radius, uint color, float thickness = 1f)
        => this.draw.AddCircle(this.W2S(center), radius * this.scale, color, 48, thickness);

    public override void AddCircleFilled(WPos center, float radius, uint color)
        => this.draw.AddCircleFilled(this.W2S(center), radius * this.scale, color, 48);

    public override Vector2 WorldPositionToScreenPosition(WPos p) => this.W2S(p);

    public override void TextWorld(WPos center, string text, uint color, float fontSize = 17f, uint outlineColor = 0u, float outlineWidth = 0f)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var size = ImGui.CalcTextSize(text);
        var at = this.W2S(center) - (size * 0.5f);

        // four offset copies: ImGui has no stroked text
        if (outlineWidth > 0f && outlineColor != 0u)
            for (var dx = -1; dx <= 1; dx += 2)
                for (var dy = -1; dy <= 1; dy += 2)
                    this.draw.AddText(at + new Vector2(dx * outlineWidth, dy * outlineWidth), outlineColor, text);

        this.draw.AddText(at, color, text);
    }

    public override void IconWorld(WPos center, char glyph, uint color, float fontSize = 17f)
    {
        var s = glyph.ToString();
        using var font = Service.PluginInterface.UiBuilder.IconFontHandle?.Push();
        var size = ImGui.CalcTextSize(s);
        this.draw.AddText(this.W2S(center) - (size * 0.5f), color, s);
    }

    public override void AddLine(WPos a, WPos b, uint color, float thickness = 1f)
        => this.draw.AddLine(this.W2S(a), this.W2S(b), color, thickness);

    /// <summary>No outline: modules tile areas with these, and an outline would draw every seam.</summary>
    public override void AddTriangleFilled(WPos a, WPos b, WPos c, uint color)
    {
        if (this.ClipZones)
        {
            this.DrawMesh(this.meshes.GetTriangle(a, b, c), color, outline: false);
            return;
        }

        this.draw.AddTriangleFilled(this.W2S(a), this.W2S(b), this.W2S(c), color);
    }

    public override void ActorMarker(WPos pos, Angle rotation, float radius, uint color)
    {
        var r = MathF.Max(radius, 0.5f);
        // the ring is the hitbox; the facing arrow is capped so a large boss is not a screen-filling triangle
        var ar = MathF.Min(r, 1.5f);
        var fwd = rotation.ToDirection();
        var side = fwd.OrthoL();
        var tip = this.W2S(pos + fwd * ar);
        var bl = this.W2S(pos - fwd * ar * 0.6f + side * ar * 0.7f);
        var br = this.W2S(pos - fwd * ar * 0.6f - side * ar * 0.7f);
        this.draw.AddTriangleFilled(tip, bl, br, color);
        this.draw.AddCircle(this.W2S(pos), r * this.scale, WithAlpha(color, 160), 24, 1.5f);
    }

    /// <summary>An eye, upright whatever the rotation, its size clamped in pixels to stay readable at any zoom.</summary>
    public override void Eye(WPos pos, float radius, uint color)
    {
        const float minHalfWidth = 7f;   // pixels; below this the lids merge into a blob
        const float maxHalfWidth = 16f;
        var c = this.W2S(pos);
        var w = Math.Clamp(radius * this.scale, minHalfWidth, maxHalfWidth);
        var h = w * 0.62f;

        // two parabolic lids meeting at the corners
        const int segments = 10;
        for (var side = -1; side <= 1; side += 2)
        {
            var prev = new Vector2(c.X - w, c.Y);
            for (var i = 1; i <= segments; ++i)
            {
                var tt = -1f + (2f * i / segments);
                var next = new Vector2(c.X + (tt * w), c.Y + (side * h * (1f - (tt * tt))));
                this.draw.AddLine(prev, next, color, 1.6f);
                prev = next;
            }
        }

        this.draw.AddCircleFilled(c, h * 0.52f, color, 12);           // pupil
        this.draw.AddCircle(c, h * 0.52f, WithAlpha(color, 90), 12, 1f);
    }

    public override void DrawBoundary()
    {
        if (this.Bounds is ArenaBoundsCustom)
        {
            // the combined floor; a custom arena's own Contour is only its largest piece
            foreach (var ring in this.meshes.FieldOutlines())
                this.PolylineRel(ring.Points, default, Colors.Border, 2f, closed: true);
            return;
        }
        this.Polyline(this.Bounds.Contour(this.Center), Colors.Border, 2f, closed: true);
        var inner = this.Bounds.InnerContour(this.Center);
        if (inner != null)
            this.Polyline(inner, Colors.Border, 2f, closed: true); // donut hole
        foreach (var obstacle in this.Bounds.Obstacles(this.Center))
            this.Polyline(obstacle, Colors.Border, 2f, closed: true); // boulders/pillars cut out of the field
    }

    // world directions, in Minerva's (X = east, Z = south) frame
    private static readonly (string Label, WDir Dir)[] Cardinals =
    [
        ("N", new WDir(0f, -1f)),
        ("E", new WDir(1f, 0f)),
        ("S", new WDir(0f, 1f)),
        ("W", new WDir(-1f, 0f)),
    ];

    /// <summary>Cardinal letters just outside the boundary; they follow the radar's rotation.</summary>
    public void DrawCompass()
    {
        var radius = this.Bounds.Extent;
        if (radius <= 0f)
            return;

        foreach (var (label, dir) in Cardinals)
        {
            var at = this.W2S(this.Center + dir * radius);
            var outward = at - this.screenCenter;
            var len = outward.Length();
            if (len > 0.01f)
                at += outward / len * 8f; // clear the boundary stroke; Begin() reserves the margin for this
            this.draw.AddText(at - ImGui.CalcTextSize(label) * 0.5f, Colors.Border, label);
        }
    }

    /// <summary>
    /// Paint over everything beyond the arena edge with <paramref name="background"/>, alpha as given, by pushing
    /// each boundary edge outward from the centre. Call after module content, then redraw the boundary.
    /// </summary>
    public void ClipOutsideArena(uint background)
    {
        if ((background >> 24) == 0u)
            return;

        const float k = 4f; // radial blow-up factor; boundary sits at ~half-canvas so 4x always clears the corners
        // Without a clip rect the mask paints over the widgets the window has already drawn.
        this.draw.PushClipRect(this.canvasTopLeft, this.canvasTopLeft + this.canvasSize, true);
        if (this.Bounds is ArenaBoundsCustom)
        {
            // a custom floor need not be visible whole from its centre (Lauda's nubs), so the mask is cut from the
            // floor itself; half the canvas diagonal reaches every corner at any rotation
            this.DrawMesh(this.meshes.OutsideField((this.canvasSize.Length() * 0.5f / this.scale) + 1f), background, outline: false);
            this.draw.PopClipRect();
            return;
        }
        var aa = this.SuspendAntiAliasedFill();
        var contour = this.Bounds.Contour(this.Center);
        if (contour.Count >= 3)
        {
            for (var i = 0; i < contour.Count; ++i)
            {
                var a = this.W2S(contour[i]);
                var b = this.W2S(contour[(i + 1) % contour.Count]);
                var oa = this.screenCenter + (a - this.screenCenter) * k;
                var ob = this.screenCenter + (b - this.screenCenter) * k;
                this.draw.AddTriangleFilled(a, b, ob, background);
                this.draw.AddTriangleFilled(a, ob, oa, background);
            }
        }

        var inner = this.Bounds.InnerContour(this.Center);
        if (inner != null)
            this.FillConvex(inner, background); // mask the donut hole too
        foreach (var obstacle in this.Bounds.Obstacles(this.Center))
            this.FillConvex(obstacle, background); // and each interior obstacle
        this.draw.Flags = aa;
        this.draw.PopClipRect();
    }

    /// <summary>
    /// A zone's triangles written straight into the draw list, then its outline at full alpha. Raw triangles have no
    /// anti-aliased fringe, so shared edges show no seam; the outline gives the smooth edge.
    /// </summary>
    private void DrawMesh(ZoneMeshes.Mesh mesh, uint color, bool outline)
    {
        var verts = mesh.Vertices;
        var indices = mesh.Indices;
        if (verts.Length > 0 && indices.Length > 0)
        {
            if (verts.Length >= ushort.MaxValue)
            {
                // past what one 16-bit reservation can address
                var aa = this.SuspendAntiAliasedFill();
                for (var i = 0; i + 2 < indices.Length; i += 3)
                    this.draw.AddTriangleFilled(this.R2S(verts[indices[i]]), this.R2S(verts[indices[i + 1]]), this.R2S(verts[indices[i + 2]]), color);
                this.draw.Flags = aa;
            }
            else
            {
                // PrimReserve may open a new draw command (a new vertex offset) when this list nears 65,536 vertices,
                // so the base index is read after it
                this.draw.PrimReserve(indices.Length, verts.Length);
                var uv = this.draw.Data.Handle->TexUvWhitePixel;
                var vtx = this.draw.VtxWritePtr.Handle;
                var idx = this.draw.IdxWritePtr;
                var baseIndex = this.draw.VtxCurrentIdx;
                for (var i = 0; i < verts.Length; ++i)
                    vtx[i] = new ImDrawVert(this.R2S(verts[i]), uv, color);
                for (var i = 0; i < indices.Length; ++i)
                    idx[i] = (ushort)(baseIndex + (uint)indices[i]);
                this.draw.VtxWritePtr = new ImDrawVertPtr(vtx + verts.Length);
                this.draw.IdxWritePtr = idx + indices.Length;
                this.draw.VtxCurrentIdx = baseIndex + (uint)verts.Length;
            }
        }

        if (!outline)
            return;
        var outlineColor = WithAlpha(color, 255);
        foreach (var o in mesh.Outlines)
            this.PolylineRel(o.Points, default, outlineColor, 1.5f, o.Closed);
    }

    /// <summary>
    /// Turns anti-aliased fill off for triangles that tile one surface and returns the flags to restore. ImGui
    /// feathers each triangle's edge, so a shared edge shows as a hairline.
    /// </summary>
    private ImDrawListFlags SuspendAntiAliasedFill()
    {
        var saved = this.draw.Flags;
        this.draw.Flags = saved & ~ImDrawListFlags.AntiAliasedFill;
        return saved;
    }

    /// <summary>One polyline per ring, not one line per edge: half the vertices, and joined corners.</summary>
    private void PolylineRel(ReadOnlySpan<WDir> ring, WDir delta, uint color, float thickness, bool closed)
    {
        if (ring.Length < 2)
            return;
        if (this.points.Length < ring.Length)
            this.points = new Vector2[ring.Length * 2];
        for (var i = 0; i < ring.Length; ++i)
            this.points[i] = this.R2S(ring[i] + delta);
        this.draw.AddPolyline(ref this.points[0], ring.Length, color, closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
    }

    private void Polyline(IReadOnlyList<WPos> contour, uint color, float thickness, bool closed)
    {
        if (contour.Count < 2)
            return;
        if (this.points.Length < contour.Count)
            this.points = new Vector2[contour.Count * 2];
        for (var i = 0; i < contour.Count; ++i)
            this.points[i] = this.W2S(contour[i]);
        this.draw.AddPolyline(ref this.points[0], contour.Count, color, closed && contour.Count > 2 ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
    }

    private void FillConvex(IReadOnlyList<WPos> contour, uint color)
    {
        if (contour.Count < 3)
            return;
        var aa = this.SuspendAntiAliasedFill();
        var p0 = this.W2S(contour[0]);
        for (var i = 1; i < contour.Count - 1; ++i)
            this.draw.AddTriangleFilled(p0, this.W2S(contour[i]), this.W2S(contour[i + 1]), color);
        this.draw.Flags = aa;
    }

    private static uint WithAlpha(uint color, byte alpha) => (color & 0x00FFFFFFu) | ((uint)alpha << 24);
}
