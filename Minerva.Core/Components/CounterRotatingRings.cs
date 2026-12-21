using System.Runtime.InteropServices;

namespace Minerva.Components;

/// <summary>
/// Concentric bands of ground AOE, each with a few safe openings, that rotate and then stop; anything not in an
/// opening then dies. Openings are drawn where they will be at <see cref="Resolve"/>, so standing still in one
/// is correct. Angular velocity is per band and signed: two bands counter-rotate by carrying opposite signs.
/// </summary>
public class CounterRotatingRings(ModuleBase module, uint aid = default) : GenericAOEs(module, aid, "Get to a gap before the rings stop!")
{
    /// <summary>
    /// One band. An inner radius of 0 makes it a full disc. <c>SafeCenters</c> are the bearings of the openings'
    /// centres at <see cref="CounterRotatingRings.ReferenceTime"/>.
    /// </summary>
    public readonly record struct Band(
        float InnerRadius,
        float OuterRadius,
        Angle[] SafeCenters,
        Angle SafeHalfWidth,
        Angle AngularVelocity);

    public readonly List<Band> Bands = [];

    /// <summary>Centre the bands turn about; the arena centre when unset. Not named Center, which every component inherits.</summary>
    public WPos? CenterOverride;

    /// <summary>When rotation stops and the mechanic resolves. Nothing is drawn until this is set.</summary>
    public DateTime Resolve;

    /// <summary>Radius of the permanently lethal disc at the centre, or 0 for none. Forbidden at once, not at <see cref="Resolve"/>.</summary>
    public float LethalCore;

    /// <summary>When the bearings in <see cref="Band.SafeCenters"/> were observed. Default means now.</summary>
    public DateTime ReferenceTime;

    private readonly List<AOEInstance> aoes = [];
    private readonly List<(WPos Center, float Inner, float Outer, Angle Dir, Angle HalfWidth)> safeSpots = [];

    /// <summary>The openings, as they will be when the mechanic resolves. Empty until <see cref="Resolve"/> is set.</summary>
    public IReadOnlyList<(WPos Center, float Inner, float Outer, Angle Dir, Angle HalfWidth)> SafeSpots => this.safeSpots;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.aoes);

    /// <summary>
    /// Turn rate from an actor seen at two bearings a known time apart, taking the shorter way round. Only valid
    /// while the ring turns less than half a revolution between samples.
    /// </summary>
    public static Angle MeasureAngularVelocity(Angle before, Angle after, double seconds)
        => seconds > 0d ? new Angle((after - before).Normalized().Rad / (float)seconds) : default;

    public override void Update()
    {
        this.aoes.Clear();
        this.safeSpots.Clear();
        if (this.Resolve == default || this.Bands.Count == 0)
            return;

        var center = this.CenterOverride ?? this.Module.Center;
        var reference = this.ReferenceTime == default ? this.World.CurrentTime : this.ReferenceTime;
        var secondsOfTurn = (this.Resolve - reference).TotalSeconds;

        if (this.LethalCore > 0f)
        {
            // No activation: forbidden now, not when the rings stop.
            var core = new AOEShapeCircle(this.LethalCore);
            this.aoes.Add(new AOEInstance(core, center, default, default, shapeDistance: core.Distance(center, default)));
        }

        foreach (var band in this.Bands)
        {
            if (band.SafeCenters.Length == 0 || band.OuterRadius <= band.InnerRadius)
                continue;

            // where each opening will have turned to by the time it stops
            var drift = new Angle(band.AngularVelocity.Rad * (float)secondsOfTurn);
            var openings = new Angle[band.SafeCenters.Length];
            for (var i = 0; i < openings.Length; ++i)
                openings[i] = (band.SafeCenters[i] + drift).Normalized();

            foreach (var o in openings)
                this.safeSpots.Add((center, band.InnerRadius, band.OuterRadius, o, band.SafeHalfWidth));

            foreach (var (from, to) in Gaps(openings, band.SafeHalfWidth))
            {
                var half = new Angle((to - from).Rad * 0.5f);
                var mid = new Angle(from.Rad + half.Rad);
                var shape = new AOEShapeDonutSector(band.InnerRadius, band.OuterRadius, half);
                this.aoes.Add(new AOEInstance(shape, center, mid, this.Resolve, shapeDistance: shape.Distance(center, mid)));
            }
        }
    }

    /// <summary>
    /// The dangerous arcs: everything between one opening's trailing edge and the next one's leading edge.
    /// Empty when the openings overlap.
    /// </summary>
    private static List<(Angle From, Angle To)> Gaps(Angle[] openings, Angle halfWidth)
    {
        List<(Angle, Angle)> gaps = [];
        var sorted = new float[openings.Length];
        for (var i = 0; i < openings.Length; ++i)
            sorted[i] = openings[i].Normalized().Rad;
        Array.Sort(sorted);

        for (var i = 0; i < sorted.Length; ++i)
        {
            var from = sorted[i] + halfWidth.Rad;
            var to = sorted[(i + 1) % sorted.Length] - halfWidth.Rad;
            if (i == sorted.Length - 1)
                to += Angle.DoublePI; // last gap wraps past the seam back to the first opening

            var span = to - from;
            if (span <= 0f)
                continue; // openings overlap here: no wall between them
            gaps.Add((new Angle(from), new Angle(to)));
        }

        return gaps;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);

        // Pull toward an opening, or the dodge settles just outside the outer ring, which the fight rarely leaves safe.
        foreach (var (center, inner, outer, dir, halfWidth) in this.safeSpots)
        {
            // Aim at the middle of the opening, but never nearer the centre than the lethal core.
            var band = MathF.Max(inner, this.LethalCore);
            if (outer <= band)
                continue;
            var mid = (band + outer) * 0.5f;
            hints.GoalZones.Add(AIHints.GoalDonut(center, band, outer, 0.5f));
            hints.GoalZones.Add(AIHints.GoalSingleTarget(center + (dir.ToDirection() * mid), MathF.Max(halfWidth.Rad * mid, 1f), 1f));
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        // The openings, where they will be when it stops, drawn on top so they read as the destination.
        foreach (var (center, inner, outer, dir, halfWidth) in this.safeSpots)
            this.Arena.ZoneCone(center, inner, outer, dir, halfWidth, Colors.SafeFromAOE);
    }
}
