using System.Runtime.InteropServices;

namespace Minerva.Components;

/// <summary>
/// Towers that each need a set number of players standing in them.
/// Ported from BossmodReborn's GenericTowers (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class GenericTowers(ModuleBase module, uint aid = default, bool prioritizeInsufficient = false) : CastCounter(module, aid)
{
    /// <summary>Outline a plain circular tower without needing a <see cref="Tower"/> to hold it.</summary>
    public static void DrawTower(Arena arena, WPos pos, float radius, bool shouldSoak)
        => arena.ZoneCircleOutline(pos, radius, shouldSoak ? Colors.Safe : Colors.Danger, 2f);

    /// <summary>Filled when you should soak it, an outline when not. Static for modules that keep their own towers.</summary>
    public static void DrawTower(Arena arena, ref Tower t, bool shouldSoak)
    {
        // By the tower's own shape: some fights use rectangles or cones.
        if (shouldSoak)
            arena.ZoneShape(t.Shape, t.Position, t.Rotation, Colors.SafeFromAOE);
        else
            arena.OutlineShape(t.Shape, t.Position, t.Rotation, Colors.Danger);
    }

    public struct Tower
    {
        public Tower(WPos position, float radius, int minSoakers = 1, int maxSoakers = 1, BitMask forbiddenSoakers = default, DateTime activation = default, ulong actorID = default, ShapeDistance? shapeDistance = null, ShapeDistance? invertedShapeDistance = null)
            : this(position, new AOEShapeCircle(radius), minSoakers, maxSoakers, forbiddenSoakers, activation, default, actorID, shapeDistance, invertedShapeDistance) { }

        public Tower(WPos position, AOEShape shape, int minSoakers = 1, int maxSoakers = 1, BitMask forbiddenSoakers = default, DateTime activation = default, Angle rotation = default, ulong actorID = default, ShapeDistance? shapeDistance = null, ShapeDistance? invertedShapeDistance = null)
        {
            this.ShapeDistance = shapeDistance;
            this.InvertedShapeDistance = invertedShapeDistance;
            this.Position = position;
            this.Shape = shape;
            this.MinSoakers = minSoakers;
            this.MaxSoakers = maxSoakers;
            this.ForbiddenSoakers = forbiddenSoakers;
            this.Activation = activation;
            this.Rotation = rotation;
            this.ActorID = actorID;
        }

        /// <summary>Distance field for a tower <see cref="Shape"/> cannot express; null derives it from the shape.</summary>
        public ShapeDistance? ShapeDistance;

        /// <summary>The same field inverted — the "you must be inside this tower" form.</summary>
        public ShapeDistance? InvertedShapeDistance;

        public WPos Position;
        public Angle Rotation;
        public AOEShape Shape;
        public int MinSoakers;
        public int MaxSoakers;
        public BitMask ForbiddenSoakers;
        public DateTime Activation;
        public ulong ActorID;

        public readonly bool IsInside(WPos pos) => this.Shape.Check(pos, this.Position, this.Rotation);
        public readonly bool IsInside(Actor actor) => this.IsInside(actor.Position);

        /// <summary>Forbidden soakers are not counted.</summary>
        public readonly int NumInside(ModuleBase module)
        {
            var count = 0;
            for (var i = 0; i < PartyState.MaxSlots; ++i)
            {
                if (this.ForbiddenSoakers[i])
                    continue;
                var a = module.World.Party.Actor(i);
                if (a != null && this.IsInside(a))
                    ++count;
            }
            return count;
        }

        public readonly bool CorrectAmountInside(ModuleBase module) => this.NumInside(module) is var c && c >= this.MinSoakers && c <= this.MaxSoakers;
        public readonly bool InsufficientAmountInside(ModuleBase module) => this.NumInside(module) < this.MaxSoakers;
    }

    public List<Tower> Towers = [];
    public readonly bool PrioritizeInsufficient = prioritizeInsufficient;

    public virtual ReadOnlySpan<Tower> ActiveTowers(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.Towers);

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        var towers = this.ActiveTowers(slot, actor);
        if (towers.Length == 0)
            return;

        foreach (ref readonly var t in towers)
        {
            if (t.ForbiddenSoakers[slot] && t.IsInside(actor))
            {
                hints.Add("GTFO from tower!");
                return;
            }
        }

        foreach (ref readonly var t in towers)
        {
            if (!t.ForbiddenSoakers[slot] && t.IsInside(actor))
            {
                var count = t.NumInside(this.Module);
                if (count < t.MinSoakers)
                    hints.Add("Too few soakers in the tower!");
                else if (count > t.MaxSoakers)
                    hints.Add("Too many soakers in the tower!");
                else
                    hints.Add("Soak the tower!", false);
                return;
            }
        }

        foreach (ref readonly var t in towers)
        {
            if (!t.ForbiddenSoakers[slot] && t.InsufficientAmountInside(this.Module))
            {
                hints.Add("Soak the tower!");
                return;
            }
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        var towers = this.ActiveTowers(pcSlot, pc);
        foreach (ref readonly var t in towers)
        {
            if (t.ForbiddenSoakers[pcSlot])
            {
                this.Arena.OutlineShape(t.Shape, t.Position, t.Rotation, Colors.Danger, 2f);
                continue;
            }
            var numInside = t.NumInside(this.Module);
            var safe = numInside < t.MaxSoakers || (t.IsInside(pc) && numInside <= t.MaxSoakers);
            this.Arena.OutlineShape(t.Shape, t.Position, t.Rotation, safe ? Colors.Safe : Colors.Danger, 2f);
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var towers = this.ActiveTowers(slot, actor);
        foreach (ref readonly var t in towers)
            if (t.ForbiddenSoakers[slot])
                hints.AddForbiddenZone(t.Shape, t.Position, t.Rotation, t.Activation);
    }
}

/// <summary>
/// A circular tower at the target location of each watched cast.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class CastTowers(ModuleBase module, uint aid, float radius, int minSoakers = 1, int maxSoakers = 1) : GenericTowers(module, aid)
{
    public readonly float Radius = radius;
    public readonly int MinSoakers = minSoakers;
    public readonly int MaxSoakers = maxSoakers;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == this.WatchedAction)
            this.Towers.Add(new Tower(cast.LocXZ, this.Radius, this.MinSoakers, this.MaxSoakers, activation: this.Module.CastFinishAt(cast), actorID: caster.InstanceID));
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID != this.WatchedAction)
            return;
        for (var i = 0; i < this.Towers.Count; ++i)
        {
            if (this.Towers[i].ActorID == caster.InstanceID)
            {
                this.Towers.RemoveAt(i);
                return;
            }
        }
    }
}
