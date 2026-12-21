using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Minerva.Ui;

/// <summary>The values are the shared layout's edge numbers, the same in Daedalus and Charon.</summary>
public enum DockEdge
{
    Left = 0,
    Right = 1,
    Top = 2,
    Bottom = 3,
}

/// <summary>
/// Which edge tab's panel is out: opened by pointing, closed a moment after the pointer leaves, pinned by a click.
/// Ported from Daedalus's edge dock (<c>Daedalus/Windows/Dock/EdgeDock.cs</c>). Pure: no Dalamud or ImGui.
/// </summary>
public sealed class DockHover
{
    private DateTime lastTouchedUtc;

    public string? Open { get; private set; }
    public string? Pinned { get; private set; }

    /// <summary>The panel the plugin holds out (the radar during a fight) until <see cref="Release"/>; a pin outlasts it.</summary>
    public string? Held { get; private set; }

    /// <param name="panelBusy">The pointer is on the open panel, or the panel is mid-interaction (a combo open).</param>
    public void Update(string? hoveredTab, bool panelBusy, DateTime nowUtc, TimeSpan closeDelay, IReadOnlyList<string> visible)
    {
        // a tab that is no longer shown takes its panel (and its pin, and its hold) with it
        if (this.Pinned is { } pinned && !visible.Contains(pinned))
            this.Pinned = null;
        if (this.Held is { } held && !visible.Contains(held))
            this.Held = null;
        if (this.Open is { } open && !visible.Contains(open))
            this.Open = null;

        if (hoveredTab is { } hovered && visible.Contains(hovered))
        {
            this.Open = hovered;
            this.lastTouchedUtc = nowUtc;
            return;
        }

        if (panelBusy)
        {
            this.lastTouchedUtc = nowUtc;
            return;
        }

        if (this.Open != null && nowUtc - this.lastTouchedUtc > closeDelay)
            this.Open = this.Pinned ?? this.Held; // back to the pinned or held panel, or to nothing
    }

    /// <summary>Holds a panel out until <see cref="Release"/>: the dock returns to it when the pointer leaves another tab.</summary>
    public void Hold(string tab)
    {
        this.Held = tab;
        this.Open = tab;
    }

    /// <summary>Lets a held panel go: it closes after the usual delay, unless the user pinned it.</summary>
    public void Release(string tab)
    {
        if (this.Held == tab)
            this.Held = null;
    }

    /// <summary>A click on a tab: pin it, or unpin it if it already was.</summary>
    public void Click(string tab)
    {
        this.Pinned = this.Pinned == tab ? null : tab;
        if (this.Pinned != null)
            this.Open = this.Pinned;
    }
}

/// <summary>
/// The dock's geometry. ImGui cannot draw rotated text, so a label is drawn normally and its vertices turned a
/// quarter-turn anticlockwise about a pivot, to read bottom-to-top. Ported from Daedalus's.
/// </summary>
public static class DockMath
{
    /// <summary>Where to draw the unrotated text so that, turned, its box has this top-left corner.</summary>
    public static Vector2 PivotFor(Vector2 topLeft, Vector2 textSize) => new(topLeft.X, topLeft.Y + textSize.X);

    /// <summary>A quarter-turn anticlockwise about <paramref name="pivot"/>, in screen space (Y grows downward).</summary>
    public static Vector2 TurnUp(Vector2 point, Vector2 pivot)
    {
        var d = point - pivot;
        return pivot + new Vector2(d.Y, -d.X);
    }

    /// <summary>
    /// A vertex of text drawn at <paramref name="drawnAt"/>, turned and moved so the text's origin lands on
    /// <paramref name="pivot"/>. ImGui drops off-screen glyphs before they are turned, so draw where the whole line
    /// is on screen, then place it with this.
    /// </summary>
    public static Vector2 TurnUpAndPlace(Vector2 point, Vector2 drawnAt, Vector2 pivot)
    {
        var d = point - drawnAt;
        return pivot + new Vector2(d.Y, -d.X);
    }

    /// <summary>Top and bottom tabs run along the edge; left and right ones stand up the edge.</summary>
    public static bool IsHorizontal(DockEdge edge) => edge is DockEdge.Top or DockEdge.Bottom;

    /// <summary>The screen edge closest to <paramref name="point"/> — where a dragged tab lands when let go.</summary>
    public static DockEdge NearestEdge(Vector2 point, Vector2 workPos, Vector2 workSize)
    {
        var best = DockEdge.Left;
        var bestDistance = point.X - workPos.X;

        void Consider(DockEdge edge, float distance)
        {
            if (distance < bestDistance)
            {
                best = edge;
                bestDistance = distance;
            }
        }

        Consider(DockEdge.Right, workPos.X + workSize.X - point.X);
        Consider(DockEdge.Top, point.Y - workPos.Y);
        Consider(DockEdge.Bottom, workPos.Y + workSize.Y - point.Y);
        return best;
    }

    /// <summary>How far along <paramref name="edge"/> a point is, as a fraction of the edge (0..1).</summary>
    public static float AlongFraction(DockEdge edge, Vector2 point, Vector2 workPos, Vector2 workSize)
    {
        var fraction = IsHorizontal(edge)
            ? (point.X - workPos.X) / MathF.Max(1f, workSize.X)
            : (point.Y - workPos.Y) / MathF.Max(1f, workSize.Y);
        return Math.Clamp(fraction, 0f, 1f);
    }

    /// <summary>
    /// A tab's rectangle: <paramref name="start"/> along the edge (its top, or its left on the top and bottom edges),
    /// <paramref name="length"/> long, <paramref name="thickness"/> out from the edge.
    /// </summary>
    public static (Vector2 Min, Vector2 Size) TabRect(
        DockEdge edge, float start, float length, float thickness, Vector2 workPos, Vector2 workSize) => edge switch
    {
        DockEdge.Right => (new Vector2(workPos.X + workSize.X - thickness, start), new Vector2(thickness, length)),
        DockEdge.Top => (new Vector2(start, workPos.Y), new Vector2(length, thickness)),
        DockEdge.Bottom => (new Vector2(start, workPos.Y + workSize.Y - thickness), new Vector2(length, thickness)),
        _ => (new Vector2(workPos.X, start), new Vector2(thickness, length)),
    };

    /// <summary>
    /// Where an open tab's panel goes: beside the tab on its screen side, slid back along the edge to stay on screen.
    /// Returns the window position and its pivot, as for SetNextWindowPos.
    /// </summary>
    public static (Vector2 Pos, Vector2 Pivot) PanelPlacement(
        DockEdge edge, Vector2 tabMin, Vector2 tabSize, Vector2 panelSize, Vector2 workPos, Vector2 workSize, float gap)
    {
        const float margin = 4f;
        var y = MathF.Max(workPos.Y + margin, MathF.Min(tabMin.Y, workPos.Y + workSize.Y - panelSize.Y - margin));
        var x = MathF.Max(workPos.X + margin, MathF.Min(tabMin.X, workPos.X + workSize.X - panelSize.X - margin));

        return edge switch
        {
            DockEdge.Right => (new Vector2(tabMin.X - gap, y), new Vector2(1f, 0f)),
            DockEdge.Top => (new Vector2(x, tabMin.Y + tabSize.Y + gap), Vector2.Zero),
            DockEdge.Bottom => (new Vector2(x, tabMin.Y - gap), new Vector2(0f, 1f)),
            _ => (new Vector2(tabMin.X + tabSize.X + gap, y), Vector2.Zero),
        };
    }
}

/// <summary>One tab as the shared layout sees it. Key is "Owner/TabId", the owner being the plugin; Length is in pixels.</summary>
/// <param name="Along">Where the tab wants its centre, as a fraction of the edge from its top or left end.</param>
/// <param name="Order">Settles ties, smallest first: the plugin's order × 100 + the tab's index.</param>
/// <param name="SeenMs">When it last published, on <see cref="Environment.TickCount64"/>.</param>
public readonly record struct DockSlot(string Key, int Edge, float Along, float Length, int Order, long SeenMs)
{
    public string Owner => this.Key.IndexOf('/') is var i and >= 0 ? this.Key[..i] : this.Key;
}

/// <summary>One of this plugin's tabs, asking for a place.</summary>
public readonly record struct DockRequest(string Id, DockEdge Edge, float Along, float Length);

/// <summary>
/// Where every edge tab goes, across every plugin that docks tabs. Tabs that would overlap form a group laid end to
/// end, centred on the average of where its tabs want to be and kept on screen.
/// Daedalus and Charon hold the same rules (<c>DockLayout.cs</c>): all three must agree, or they draw over each other.
/// </summary>
public static class DockLayout
{
    /// <summary>The data-share tag Daedalus and Charon use for the shared list; change all three or none.</summary>
    public const string ShareTag = "EdgeDock.Layout.v2";

    /// <summary>A tab that has not published for this long is gone.</summary>
    public const long StaleMs = 1000;

    /// <summary>Space between two tabs of one plugin.</summary>
    public const float TabGap = 4f;

    /// <summary>Space between two plugins' tabs — wider, so you can see where one plugin's run ends.</summary>
    public const float GroupGap = 10f;

    public static float GapBetween(DockSlot a, DockSlot b) => a.Owner == b.Owner ? TabGap : GroupGap;

    /// <summary>Where each live tab on <paramref name="edge"/> starts along it, keyed by <see cref="DockSlot.Key"/>.</summary>
    public static Dictionary<string, float> Resolve(int edge, IEnumerable<DockSlot> slots, long nowMs, float workStart, float workLength)
    {
        var live = slots
            .Where(s => s.Edge == edge && s.Length > 0f && nowMs - s.SeenMs <= StaleMs)
            .OrderBy(s => s.Along)
            .ThenBy(s => s.Order)
            .ThenBy(s => s.Key, StringComparer.Ordinal)
            .ToList();

        var groups = new List<List<DockSlot>>();
        var starts = new List<float>();
        foreach (var slot in live)
        {
            groups.Add([slot]);
            starts.Add(StartOf(groups[^1], workStart, workLength));

            // overlapping the group before it (or too close): join it, and settle the joined group afresh
            while (groups.Count >= 2)
            {
                var a = groups.Count - 2;
                var b = a + 1;
                if (starts[a] + LengthOf(groups[a]) + GapBetween(groups[a][^1], groups[b][0]) <= starts[b])
                    break;

                groups[a].AddRange(groups[b]);
                groups.RemoveAt(b);
                starts.RemoveAt(b);
                starts[a] = StartOf(groups[a], workStart, workLength);
            }
        }

        var result = new Dictionary<string, float>();
        for (var g = 0; g < groups.Count; g++)
        {
            var at = starts[g];
            var group = groups[g];
            for (var i = 0; i < group.Count; i++)
            {
                result[group[i].Key] = at;
                if (i + 1 < group.Count)
                    at += group[i].Length + GapBetween(group[i], group[i + 1]);
            }
        }

        return result;
    }

    private static float LengthOf(List<DockSlot> group)
    {
        var length = 0f;
        for (var i = 0; i < group.Count; i++)
            length += group[i].Length + (i + 1 < group.Count ? GapBetween(group[i], group[i + 1]) : 0f);
        return length;
    }

    /// <summary>Centres the group on the average of its tabs' <see cref="DockSlot.Along"/>, kept on screen.</summary>
    private static float StartOf(List<DockSlot> group, float workStart, float workLength)
    {
        var wanted = 0f;
        foreach (var slot in group)
            wanted += workStart + Math.Clamp(slot.Along, 0f, 1f) * workLength;
        wanted /= group.Count;

        var length = LengthOf(group);
        var latest = MathF.Max(workStart, workStart + workLength - length);
        return Math.Clamp(wanted - length / 2f, workStart, latest);
    }
}
