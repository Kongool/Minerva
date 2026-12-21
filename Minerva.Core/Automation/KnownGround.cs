namespace Minerva;

/// <summary>
/// Ground somebody has stood on, by two-yalm cell, kept to overrule the floor probe (a downward raycast), which
/// can reject a flat floor the whole party has just walked (Eureka Orthos).
/// </summary>
public sealed class KnownGround
{
    public const float Cell = 2f;

    /// <summary>
    /// The cap only bounds memory, about 40 bytes a cell. 32,768 fill in about 70 minutes of one Occult Crescent
    /// visit; eight times that outlasts an evening.
    /// </summary>
    public const int MaxCells = 262144;

    private readonly HashSet<(int X, int Z)> cells = [];

    public int Count => this.cells.Count;

    public void Reset() => this.cells.Clear();

    /// <summary>
    /// Full, the ground starts over: were it to stop learning, everything not yet stood on would read as wall for
    /// the rest of a long visit to an open zone (Occult Crescent).
    /// </summary>
    public void Observe(WPos p)
    {
        if (this.cells.Count >= MaxCells)
            this.cells.Clear();
        this.cells.Add(Key(p));
    }

    /// <summary>Has anyone stood in this cell?</summary>
    public bool Contains(WPos p) => this.cells.Contains(Key(p));

    /// <summary>
    /// Has anyone stood in this cell or one touching it? The test for where the dodge may send someone: the edge of
    /// walked ground is still ground.
    /// </summary>
    public bool Near(WPos p)
    {
        var (x, z) = Key(p);
        for (var dx = -1; dx <= 1; ++dx)
            for (var dz = -1; dz <= 1; ++dz)
                if (this.cells.Contains((x + dx, z + dz)))
                    return true;
        return false;
    }

    internal static (int X, int Z) Key(WPos p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Z / Cell));
}
