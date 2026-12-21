namespace Minerva;

/// <summary>
/// Learns roughly where the walkable ground is from where somebody has stood, so that with no boss module the
/// search stays where the party and the enemies stand instead of following the player off a platform. An extent,
/// not a shape: holes are the floor probe's job.
/// </summary>
public sealed class ArenaFootprint
{
    /// <summary>Below this the samples describe a spot rather than a field, and clamping to them would leave nowhere
    /// to dodge to.</summary>
    public const float MinUsableHalfExtent = 8f;

    /// <summary>Grid sanity: past this the cell count costs more than the accuracy is worth.</summary>
    public const float MaxHalfExtent = 40f;

    /// <summary>Allowance past the outermost sample: small, since people do stand on the very edge.</summary>
    public const float Margin = 2f;

    /// <summary>Samples this far above or below the player are a different storey, not this arena.</summary>
    public const float SameFloorTolerance = 8f;

    /// <summary>Enough distinct observations that one mispositioned actor cannot define the arena.</summary>
    public const int MinSamples = 24;

    private float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
    private int samples;
    private ushort zone;

    public int Samples => this.samples;

    /// <summary>Forget everything on a zone change — the previous arena says nothing about this one.</summary>
    public void EnterZone(ushort newZone)
    {
        if (newZone == this.zone)
            return;
        this.zone = newZone;
        this.Reset();
    }

    public void Reset()
    {
        this.minX = this.minZ = float.MaxValue;
        this.maxX = this.maxZ = float.MinValue;
        this.samples = 0;
    }

    /// <summary>Record one place something stood. <paramref name="dy"/> is its height above the player.</summary>
    public void Observe(WPos p, float dy = 0f)
    {
        if (MathF.Abs(dy) > SameFloorTolerance)
            return;

        this.minX = MathF.Min(this.minX, p.X);
        this.maxX = MathF.Max(this.maxX, p.X);
        this.minZ = MathF.Min(this.minZ, p.Z);
        this.maxZ = MathF.Max(this.maxZ, p.Z);
        ++this.samples;
    }

    /// <summary>The arena as observed so far, centred on the box rather than on the player; false while the evidence
    /// is too thin.</summary>
    public bool TryEstimate(out WPos center, out ArenaBounds bounds)
    {
        center = default;
        bounds = null!;
        if (this.samples < MinSamples)
            return false;

        var halfX = ((this.maxX - this.minX) * 0.5f) + Margin;
        var halfZ = ((this.maxZ - this.minZ) * 0.5f) + Margin;
        if (MathF.Max(halfX, halfZ) < MinUsableHalfExtent)
            return false;

        center = new WPos((this.minX + this.maxX) * 0.5f, (this.minZ + this.maxZ) * 0.5f);
        bounds = new ArenaBoundsRect(MathF.Min(halfX, MaxHalfExtent), MathF.Min(halfZ, MaxHalfExtent));
        return true;
    }

    /// <summary>
    /// As above, but the estimate has to contain <paramref name="near"/> (the player) to count: a deep dungeon is
    /// one territory for ten floors, so the zone reset never fires and the box is the last room's. Leaving the box
    /// forgets it.
    /// </summary>
    public bool TryEstimate(WPos near, out WPos center, out ArenaBounds bounds)
    {
        if (!this.TryEstimate(out center, out bounds))
            return false;
        if (bounds.Contains(center, near))
            return true;
        this.Reset();
        center = default;
        bounds = null!;
        return false;
    }
}
