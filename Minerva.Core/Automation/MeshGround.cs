using System.Numerics;

namespace Minerva;

/// <summary>
/// Ground the navmesh says can be walked to from where the player stands, by the same two-yalm cells as
/// <see cref="KnownGround"/>, so the dodge's guessed arena is not limited to the party's footprints. Built from
/// one answer of Ariadne's <c>Query.Mesh.ReachableCells</c>; only surfaces reachable from the player count.
/// </summary>
public sealed class MeshGround
{
    /// <summary>The Eureka zones: open field with no death barriers. Not Occult Crescent, whose critical engagements
    /// have walls the mesh does not know.</summary>
    private static readonly HashSet<ushort> Zones = [732, 763, 795, 827];

    private readonly HashSet<(int X, int Z)> cells;

    private MeshGround(ushort zone, DateTime fetchedAt, HashSet<(int X, int Z)> cells)
    {
        this.Zone = zone;
        this.FetchedAt = fetchedAt;
        this.cells = cells;
    }

    /// <summary>
    /// Does the mesh stand in for unwalked ground here? In Eureka always; in the open world (no duty,
    /// <paramref name="cfcId"/> 0) only in combat, since nothing is dodged there otherwise. Never in another duty.
    /// </summary>
    public static bool UsedIn(ushort territory, ushort cfcId, bool inCombat) => Zones.Contains(territory) || (cfcId == 0 && inCombat);

    public ushort Zone { get; }

    public DateTime FetchedAt { get; }

    public int Count => this.cells.Count;

    /// <summary>Is there ground reachable from the player in this cell?</summary>
    public bool Contains(WPos p) => this.cells.Contains(KnownGround.Key(p));

    /// <summary>
    /// The reachable cells of one <c>ReachableCells</c> answer, or null when the arrays cannot be read safely.
    /// Surface <c>i</c> is in column <c>columns[i]</c> (<c>zi * width + xi</c>), its cell starting at
    /// <paramref name="origin"/> plus <c>(xi, zi)</c> cells; <c>states[i]</c> is 1 when it is reachable.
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
