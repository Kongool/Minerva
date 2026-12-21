using System.Runtime.InteropServices;

namespace Minerva.Components;

/// <summary>
/// An "exaflare": lines of same-shaped AOEs that march across the arena, each explosion stepping a fixed
/// distance at a fixed cadence. Drive it with <see cref="Lines"/>, or use <see cref="SimpleExaflare"/> for the
/// cast-driven case.
/// </summary>
public class Exaflare(ModuleBase module, AOEShape shape, uint aid = default) : GenericAOEs(module, aid, warningText: "GTFO from exaflare!")
{
    public Exaflare(ModuleBase module, float radius, uint aid = default) : this(module, new AOEShapeCircle(radius), aid) { }

    // Spelled as BossmodReborn spells them so a ported override compiles unedited. The base never reads them.
#pragma warning disable SA1300, IDE1006 // BossmodReborn member spelling, deliberate
    protected int currentVersion, lastVersion, lastCount;
#pragma warning restore SA1300, IDE1006

    /// <summary>Colour for the line that is about to go off, and for the ones after it.</summary>
    public uint ImminentColor = Colors.Danger;
    public uint FutureColor = Colors.AOE;

    public sealed class Line(WPos next, WDir advance, DateTime nextExplosion, double timeToMove, int explosionsLeft, int maxShownExplosions, Angle rotation = default)
    {
        public WPos Next = next;
        public WDir Advance = advance;
        public DateTime NextExplosion = nextExplosion;
        public double TimeToMove = timeToMove;
        public int ExplosionsLeft = explosionsLeft;
        public int MaxShown = maxShownExplosions; // how many upcoming steps to preview

        /// <summary>BossmodReborn's name for <see cref="MaxShown"/>.</summary>
        public int MaxShownExplosions { get => this.MaxShown; set => this.MaxShown = value; }
        public Angle Rotation = rotation; // facing for directional shapes (rects/cones); irrelevant for circles
    }

    public readonly AOEShape Shape = shape;
    public readonly List<Line> Lines = [];
    private readonly List<AOEInstance> active = [];

    public Exaflare(ModuleBase module, float radius) : this(module, new AOEShapeCircle(radius)) { }

    public bool Active => this.Lines.Count > 0;

    /// <summary>
    /// The next explosion of each of the first <paramref name="count"/> lines, as (where, when, facing). A finished
    /// line gives a default entry, so the caller can index by line number.
    /// </summary>
    protected (WPos, DateTime, Angle)[] ImminentAOEs(int count)
    {
        var result = new (WPos, DateTime, Angle)[count];
        for (var i = 0; i < count && i < this.Lines.Count; ++i)
        {
            var l = this.Lines[i];
            if (l.ExplosionsLeft != 0)
                result[i] = (l.Next.Quantized(), l.NextExplosion, l.Rotation);
        }
        return result;
    }

    /// <summary>The explosions after the imminent one, for the first <paramref name="count"/> lines. Times are clamped to now.</summary>
    protected List<(WPos Position, DateTime Time, Angle Rotation)> FutureAOEs(int count)
    {
        var res = new List<(WPos, DateTime, Angle)>(count);
        var now = this.World.CurrentTime;
        for (var i = 0; i < count && i < this.Lines.Count; ++i)
        {
            var l = this.Lines[i];
            var shown = Math.Min(l.ExplosionsLeft, l.MaxShown);
            var pos = l.Next;
            var time = l.NextExplosion > now ? l.NextExplosion : now;
            for (var j = 1; j < shown; ++j)
            {
                pos += l.Advance;
                time = time.AddSeconds(l.TimeToMove);
                res.Add((pos.Quantized(), time, l.Rotation));
            }
        }

        return res;
    }

    /// <summary>A list a ported subclass builds in <c>Update</c>; it wins. Null derives the list from <see cref="Lines"/>.</summary>
    protected AOEInstance[]? Aoes;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (this.Aoes != null)
            return this.Aoes;

        this.active.Clear();
        foreach (var l in this.Lines)
        {
            if (l.ExplosionsLeft <= 0)
                continue;
            this.active.Add(new AOEInstance(this.Shape, l.Next, l.Rotation, l.NextExplosion));
            // preview a few upcoming steps marching along Advance (drawn, but not "you're in danger" yet)
            var preview = Math.Min(l.ExplosionsLeft, l.MaxShown);
            var pos = l.Next;
            var time = l.NextExplosion;
            for (var j = 1; j < preview; ++j)
            {
                pos += l.Advance;
                time = time.AddSeconds(l.TimeToMove);
                this.active.Add(new AOEInstance(this.Shape, pos, l.Rotation, time, risky: false));
            }
        }
        return CollectionsMarshal.AsSpan(this.active);
    }

    /// <summary>
    /// Every step drawn, not only the next, is danger at its own time: a line that marches faster than a player
    /// walks is only escaped sideways (Moko the Restless's Spearman's Orders steps 3.5y every 0.6s).
    /// </summary>
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (ref readonly var aoe in this.ActiveAOEs(slot, actor))
            if (this.OnViewersFloor(actor, aoe))
                hints.AddForbiddenZone(aoe);
    }

    /// <summary>Step <paramref name="line"/> one explosion forward from where the step was seen to land.
    /// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).</summary>
    protected void AdvanceLine(Line line, WPos pos)
    {
        line.Next = pos + line.Advance;
        line.NextExplosion = this.World.FutureTime(line.TimeToMove);
        line.ExplosionsLeft--;
    }

    protected void Advance(Line line)
    {
        line.Next += line.Advance;
        line.NextExplosion = this.World.FutureTime(line.TimeToMove);
        line.ExplosionsLeft--;
    }
}

/// <summary>
/// Cast-driven exaflare: each cast of <paramref name="aidFirst"/> spawns a line advancing
/// <paramref name="distance"/> along the caster's facing; every later step casts <paramref name="aidRest"/>.
/// </summary>
public class SimpleExaflare(ModuleBase module, AOEShape shape, uint aidFirst, uint aidRest, float distance, double timeToMove, int explosionsLeft, int maxShown = 3, bool locationBased = true)
    : Exaflare(module, shape)
{
    public readonly uint AidFirst = aidFirst;
    public readonly uint AidRest = aidRest;
    public readonly float Distance = distance;
    public readonly double TimeToMove = timeToMove;
    public readonly int ExplosionsLeft = explosionsLeft;
    public readonly int MaxShown = maxShown;
    public readonly bool LocationBased = locationBased;

    public SimpleExaflare(ModuleBase module, float radius, uint aidFirst, uint aidRest, float distance, double timeToMove, int explosionsLeft, int maxShown = 3, bool locationBased = true)
        : this(module, new AOEShapeCircle(radius), aidFirst, aidRest, distance, timeToMove, explosionsLeft, maxShown, locationBased) { }

    /// <summary>How many exaflare lines have run to completion.</summary>
    public int NumLinesFinished;

    private WPos CastPos(Actor caster, ActorCastInfo cast) => this.LocationBased && cast.LocXZ != default ? cast.LocXZ : caster.Position;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == this.AidFirst)
            this.Lines.Add(new Line(this.CastPos(caster, cast), this.Distance * caster.Rotation.ToDirection(),
                this.Module.CastFinishAt(cast), this.TimeToMove, this.ExplosionsLeft, this.MaxShown));
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        var id = cast.Action.ID;
        if (id != this.AidFirst && id != this.AidRest)
            return;
        var pos = this.CastPos(caster, cast);
        foreach (var l in this.Lines)
        {
            if (l.Next.AlmostEqual(pos, 1f))
            {
                this.Advance(l);
                if (l.ExplosionsLeft <= 0)
                {
                    this.Lines.Remove(l);
                    ++this.NumLinesFinished;
                }
                return;
            }
        }
    }
}
