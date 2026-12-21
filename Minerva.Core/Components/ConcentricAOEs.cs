using System.Runtime.InteropServices;

namespace Minerva.Components;

/// <summary>
/// Concentric shapes from one origin (a circle, then growing donuts) that resolve one ring at a time from the
/// centre outward. Only the next ring is drawn; <paramref name="showAll"/> previews the rest as not risky.
/// </summary>
public class ConcentricAOEs(ModuleBase module, AOEShape[] shapes, bool showAll = false, double riskyWithSecondsLeft = default) : GenericAOEs(module, warningText: "Wrong ring — move!")
{
    public sealed class Sequence(WPos origin, Angle rotation = default, DateTime nextActivation = default)
    {
        public WPos Origin = origin;
        public Angle Rotation = rotation;
        public DateTime NextActivation = nextActivation;
        public int Done; // rings already resolved: the index of the next shape to go off

        /// <summary>BossmodReborn's name for <see cref="Done"/>; its modules read it by this name.</summary>
        public int NumCastsDone { get => this.Done; set => this.Done = value; }
    }

    /// <summary>A ring is not risky until this many seconds remain: the safe ring may be the one you already stand in.</summary>
    public readonly double RiskyWithSecondsLeft = riskyWithSecondsLeft;

    public readonly AOEShape[] Shapes = shapes;
    public readonly bool ShowAll = showAll;
    public readonly List<Sequence> Sequences = [];
    private readonly List<AOEInstance> active = [];

    public bool Any => this.Sequences.Count > 0;

    public void AddSequence(WPos origin, DateTime nextActivation = default, Angle rotation = default)
        => this.Sequences.Add(new Sequence(origin, rotation, nextActivation));

    /// <summary>
    /// Advances only a sequence that has resolved exactly <paramref name="order"/> rings, for overlapping bullseyes.
    /// A negative order does nothing and reports success, matching BMR.
    /// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
    /// </summary>
    public bool AdvanceSequence(int order, WPos origin, DateTime nextActivation = default, Angle rotation = default)
    {
        if (order < 0)
            return true;

        foreach (var s in this.Sequences)
        {
            if (s.Done == order && s.Origin.AlmostEqual(origin, 1f) && s.Rotation.AlmostEqual(rotation, 0.05f))
            {
                s.NextActivation = nextActivation;
                if (++s.Done >= this.Shapes.Length)
                    this.Sequences.Remove(s);
                return true;
            }
        }
        return false;
    }

    /// <summary>Advances the sequence at <paramref name="origin"/> one ring. Returns false if no sequence matched.</summary>
    public bool AdvanceSequence(WPos origin, DateTime nextActivation = default)
    {
        foreach (var s in this.Sequences)
        {
            if (s.Origin.AlmostEqual(origin, 1f))
            {
                s.NextActivation = nextActivation;
                if (++s.Done >= this.Shapes.Length)
                    this.Sequences.Remove(s);
                return true;
            }
        }
        return false;
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        this.active.Clear();
        foreach (var s in this.Sequences)
        {
            if (s.Done >= this.Shapes.Length)
                continue;
            if (this.ShowAll)
                for (var i = s.Done; i < this.Shapes.Length; ++i)
                    this.active.Add(new AOEInstance(this.Shapes[i], s.Origin, s.Rotation, s.NextActivation, risky: i == s.Done));
            else
                this.active.Add(new AOEInstance(this.Shapes[s.Done], s.Origin, s.Rotation, s.NextActivation));
        }
        return CollectionsMarshal.AsSpan(this.active);
    }
}
