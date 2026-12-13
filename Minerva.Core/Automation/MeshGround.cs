using System.Numerics;

namespace Minerva;

/// <summary>
/// Ground the navmesh says can be walked to from where the player stands, by the same two-yalm cells as
/// <see cref="KnownGround"/>, so the dodge's guessed arena is not limited to the party's footprints.
/// <para>Built from one answer of Ariadne's <c>Query.Mesh.ReachableCells</c>: a world-aligned grid of stacked
/// walkable surfaces, each reachable from the player or cut off from it. Only reachable surfaces count, so a
/// ledge's foot, a pit or a fenced field stays what footprints made it.</para>
/// </summary>
public sealed class MeshGround
{
    /// <summary>The Eureka zones: Anemos, Pagos, Pyros, Hydatos. Open field with no death barriers, where routes
    /// bent along footprints were seen (2026-12-12). Elsewhere footprints stay the rule until the mesh has been
    /// watched there; Occult Crescent's critical engagements have walls the mesh does not know.</summary>
    private static readonly HashSet<ushort> Zones = [732, 763, 795, 827];

    private readonly HashSet<(int X, int Z)> cells;

    private MeshGround(ushort zone, DateTime fetchedAt, HashSet<(int X, int Z)> cells)
    {
        this.Zone = zone;
        this.FetchedAt = fetchedAt;
        this.cells = cells;
    }

    /// <summary>Does the mesh stand in for unwalked ground in this territory?</summary>
    public static bool UsedIn(ushort territory) => Zones.Contains(territory);

    public ushort Zone { get; }

    public DateTime FetchedAt { get; }

    public int Count => this.cells.Count;

    /// <summary>Is there ground reachable from the player in this cell?</summary>
    public bool Contains(WPos p) => this.cells.Contains(KnownGround.Key(p));

    /// <summary>
    /// The reachable cells of one <c>ReachableCells</c> answer, or null when the arrays cannot be read safely.
    /// <para>Surface <c>i</c> is in column <c>columns[i]</c> (<c>zi * width + xi</c>), its cell starting at
    /// <paramref name="origin"/> plus <c>(xi, zi)</c> cells; <c>states[i]</c> is 1 when it is reachable. A column with
    /// no reachable surface adds nothing: "no answer" must never read as "no ground", and here it cannot widen
    /// anything either.</para>
    /// </summary>
    public static MeshGround? FromGrid(ushort zone, DateTime fetchedAt, Vector2 origin, float cellSize, int width, int depth,
        int[] columns, byte[] states)
    {
        if (cellSize <= 0f || width <= 0 || depth <= 0 || columns.Length != states.Length)
            return null;

        var cells = new HashSet<(int X, int Z)>();
        for (var i = 0; i < columns.Length; ++i)
        {
            if (states[i] != 1)
                continue;
            var col = columns[i];
            if (col < 0 || col >= width * depth)
                return null;
            var xi = col % width;
            var zi = col / width;
            cells.Add(KnownGround.Key(new WPos(origin.X + ((xi + 0.5f) * cellSize), origin.Y + ((zi + 0.5f) * cellSize))));
        }

        return new MeshGround(zone, fetchedAt, cells);
    }
}
