using System.Runtime.InteropServices;

namespace Minerva.Components;

/// <summary>
/// Stack/spread base: subclasses fill <see cref="Stacks"/> and <see cref="Spreads"/>.
/// Ported from BossmodReborn's GenericStackSpread (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public abstract class GenericStackSpread(ModuleBase module, bool raidwideOnResolve = true, bool includeDeadTargets = false) : ModuleComponent(module)
{
    public struct Stack(Actor target, float radius, int minSize = 2, int maxSize = int.MaxValue, DateTime activation = default, BitMask forbiddenPlayers = default, int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
    {
        public Actor Target = target;
        public float Radius = radius;
        public int MinSize = minSize;
        public int MaxSize = maxSize;
        public DateTime Activation = activation;
        public BitMask ForbiddenPlayers = forbiddenPlayers;

        /// <summary>Floor this stack belongs to. <inheritdoc cref="ModuleComponent.ArenaProjectionLayer"/></summary>
        public int? ArenaProjectionLayer = arenaProjectionLayer;
        public bool? RestrictToArenaProjectionLayer = restrictToArenaProjectionLayer;

        public readonly int? ResolveArenaProjectionLayer(ModuleBase module)
            => this.ArenaProjectionLayer ?? module.ResolveArenaProjectionLayer(this.Target);

        public readonly bool IsInside(WPos pos) => pos.InCircle(this.Target.Position, this.Radius);
        public readonly bool IsInside(Actor actor) => this.IsInside(actor.Position);

        public readonly int NumInside(ModuleBase module)
        {
            var count = 0;
            for (var i = 0; i < PartyState.MaxSlots; ++i)
            {
                if (this.ForbiddenPlayers[i])
                    continue;
                var a = module.World.Party.Actor(i);
                if (a != null && this.IsInside(a))
                    ++count;
            }
            return count;
        }
    }

    public struct Spread(Actor target, float radius, DateTime activation = default, int? arenaProjectionLayer = null, bool? restrictToArenaProjectionLayer = null)
    {
        public Actor Target = target;
        public float Radius = radius;
        public DateTime Activation = activation;

        /// <summary>Floor this spread belongs to. <inheritdoc cref="ModuleComponent.ArenaProjectionLayer"/></summary>
        public int? ArenaProjectionLayer = arenaProjectionLayer;
        public bool? RestrictToArenaProjectionLayer = restrictToArenaProjectionLayer;

        public readonly int? ResolveArenaProjectionLayer(ModuleBase module)
            => this.ArenaProjectionLayer ?? module.ResolveArenaProjectionLayer(this.Target);
    }

    /// <summary>
    /// Whether a stack or spread on its floor concerns this actor. Always true on an arena with no declared floors.
    /// </summary>
    protected bool SpreadAppliesToArenaProjectionLayer(Actor actor, in Spread spread)
        => this.ArenaProjectionLayerApplies(actor, spread.ResolveArenaProjectionLayer(this.Module), spread.RestrictToArenaProjectionLayer);

    /// <inheritdoc cref="SpreadAppliesToArenaProjectionLayer"/>
    protected bool SpreadParticipantAppliesToArenaProjectionLayer(Actor actor, in Spread spread)
        => this.ArenaProjectionLayerParticipantApplies(actor, spread.ResolveArenaProjectionLayer(this.Module), spread.RestrictToArenaProjectionLayer);

    /// <inheritdoc cref="SpreadAppliesToArenaProjectionLayer"/>
    protected bool StackAppliesToArenaProjectionLayer(Actor actor, in Stack stack)
        => this.ArenaProjectionLayerApplies(actor, stack.ResolveArenaProjectionLayer(this.Module), stack.RestrictToArenaProjectionLayer);

    /// <inheritdoc cref="SpreadAppliesToArenaProjectionLayer"/>
    protected bool StackParticipantAppliesToArenaProjectionLayer(Actor actor, in Stack stack)
        => this.ArenaProjectionLayerParticipantApplies(actor, stack.ResolveArenaProjectionLayer(this.Module), stack.RestrictToArenaProjectionLayer);

    /// <summary>Off when a module replaces the text hints with its own.</summary>
    public bool EnableHints = true;

    public readonly bool RaidwideOnResolve = raidwideOnResolve;
    public readonly bool IncludeDeadTargets = includeDeadTargets;
    public int ExtraAISpreadThreshold = 1;
    public readonly List<Stack> Stacks = [];
    public List<Spread> Spreads = [];
    public const string StackHint = "Stack!";

    public bool Active => this.Stacks.Count + this.Spreads.Count > 0;

    public List<Stack> ActiveStacks => this.IncludeDeadTargets ? this.Stacks : this.Stacks.FindAll(s => !s.Target.IsDead);
    public List<Spread> ActiveSpreads => this.IncludeDeadTargets ? this.Spreads : this.Spreads.FindAll(s => !s.Target.IsDead);

    public bool IsStackTarget(Actor? actor) => this.Stacks.Exists(s => s.Target == actor);
    public bool IsSpreadTarget(Actor? actor) => this.Spreads.Exists(s => s.Target == actor);

    private int CountOthersInCircle(Actor? exclude, WPos center, float radius)
    {
        var count = 0;
        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            var a = this.World.Party.Actor(i);
            if (a != null && a != exclude && a.Position.InCircle(center, radius))
                ++count;
        }
        return count;
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        var spreads = this.ActiveSpreads;
        var stacks = this.ActiveStacks;

        var handled = false;
        foreach (var s in spreads)
        {
            if (s.Target == actor)
            {
                hints.Add("Spread!", this.CountOthersInCircle(actor, actor.Position, s.Radius) > 0);
                handled = true;
                break;
            }
        }
        if (!handled && this.IsStackTarget(actor))
        {
            hints.Add(StackHint, false);
            handled = true;
        }
        if (!handled)
        {
            var participating = 0;
            var unsatisfied = 0;
            foreach (var s in stacks)
            {
                if (s.ForbiddenPlayers[slot])
                    continue;
                if (s.IsInside(actor))
                {
                    ++participating;
                    continue;
                }
                if (1 + this.CountOthersInCircle(s.Target, s.Target.Position, s.Radius) < s.MinSize)
                    ++unsatisfied;
            }
            if (participating > 1)
                hints.Add(StackHint);
            else if (participating == 1)
                hints.Add(StackHint, false);
            else if (unsatisfied > 0)
                hints.Add(StackHint);
        }

        foreach (var s in spreads)
        {
            if (s.Target != actor && s.Target.Position.InCircle(actor.Position, s.Radius))
            {
                hints.Add("GTFO from spreads!");
                return;
            }
        }
        foreach (var s in stacks)
        {
            if (s.Target != actor && s.ForbiddenPlayers[slot] && s.IsInside(actor))
            {
                hints.Add("GTFO from forbidden stacks!");
                return;
            }
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var s in this.ActiveSpreads)
            this.Arena.AddCircle(s.Target.Position, s.Radius, Colors.Danger, 2f);
        foreach (var s in this.ActiveStacks)
            this.Arena.AddCircle(s.Target.Position, s.Radius, Colors.Safe, 2f);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var spreads = this.ActiveSpreads;
        var stacks = this.ActiveStacks;
        if (spreads.Count == 0 && stacks.Count == 0)
            return;
        var party = this.Raid.WithSlot(this.IncludeDeadTargets);
        if (party.Length < 2)
            return; // nobody to keep apart from, nobody to stack with

        // A spread carrier keeps off unmarked teammates too. Other carriers are exempt, or two markers would have
        // nowhere to stand.
        var isSpreadTarget = false;
        foreach (var s in spreads)
        {
            if (s.Target != actor)
            {
                hints.AddForbiddenZone(new AOEShapeCircle(s.Radius + this.ExtraAISpreadThreshold), s.Target.Position, default, s.Activation);
                continue;
            }
            isSpreadTarget = true;
            foreach (var (_, mate) in party)
            {
                if (mate == actor || this.IsSpreadTarget(mate))
                    continue;
                hints.AddForbiddenZone(new AOEShapeCircle(s.Radius + this.ExtraAISpreadThreshold), mate.Position, default, s.Activation);
            }
        }

        // A stack carrier stays near a teammate who carries nothing. Others get inside a stack with room; a full or
        // barred stack is forbidden, at twice its radius for a fellow carrier (Alexander's Mega Holy).
        var isStackTarget = false;
        foreach (var s in stacks)
        {
            if (s.Target != actor)
                continue;
            isStackTarget = true;
            var near = new List<ShapeDistance>();
            foreach (var (mateSlot, mate) in party)
            {
                if (mate == actor || s.ForbiddenPlayers[mateSlot] || this.IsSpreadTarget(mate) || this.IsStackTarget(mate))
                    continue;
                near.Add(new SDInvertedCircle(mate.Position, s.Radius * 0.5f));
            }
            if (near.Count > 0)
                hints.AddForbiddenZone(new SDIntersection([.. near]), s.Activation);
        }
        var join = new List<ShapeDistance>();
        foreach (var s in stacks)
        {
            if (s.Target == actor)
                continue;
            if (!s.ForbiddenPlayers[slot])
            {
                var numInside = s.NumInside(this.Module);
                var isInside = s.IsInside(actor);
                if (!isSpreadTarget && (!isInside && numInside < s.MaxSize || isInside && numInside <= s.MaxSize))
                {
                    join.Add(new SDInvertedCircle(s.Target.Position, s.Radius));
                    continue;
                }
            }
            hints.AddForbiddenZone(new AOEShapeCircle(isStackTarget ? 2f * s.Radius : s.Radius), s.Target.Position, default, s.Activation);
        }
        if (join.Count == 1)
            hints.AddForbiddenZone(join[0], stacks[0].Activation);
        else if (join.Count > 1)
            hints.AddForbiddenZone(new SDOutsideOfUnion([.. join]), stacks[0].Activation);
    }
}

/// <summary>
/// A <see cref="GenericStackSpread"/> with one radius for all stacks and one for all spreads.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public abstract class UniformStackSpread(ModuleBase module, float stackRadius, float spreadRadius, int minStackSize = 2, int maxStackSize = int.MaxValue, bool raidwideOnResolve = true, bool includeDeadTargets = false)
    : GenericStackSpread(module, raidwideOnResolve, includeDeadTargets)
{
    public float StackRadius = stackRadius;
    public float SpreadRadius = spreadRadius;
    public int MinStackSize = minStackSize;
    public int MaxStackSize = maxStackSize;

    public void AddStack(Actor target, DateTime activation = default, BitMask forbiddenPlayers = default)
        => this.Stacks.Add(new Stack(target, this.StackRadius, this.MinStackSize, this.MaxStackSize, activation, forbiddenPlayers));
    public void AddStacks(IEnumerable<Actor> targets, DateTime activation = default)
    {
        foreach (var target in targets)
            this.AddStack(target, activation);
    }
    public void AddSpread(Actor target, DateTime activation = default) => this.Spreads.Add(new Spread(target, this.SpreadRadius, activation));
    public void AddSpreads(IEnumerable<Actor> targets, DateTime activation = default)
    {
        foreach (var target in targets)
            this.AddSpread(target, activation);
    }
}

/// <summary>
/// Stack/spread on the targets of watched casts. Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class CastStackSpread(ModuleBase module, uint stackAID, uint spreadAID, float stackRadius, float spreadRadius, int minStackSize = 2, int maxStackSize = int.MaxValue, bool alwaysShowSpreads = false)
    : UniformStackSpread(module, stackRadius, spreadRadius, minStackSize, maxStackSize, alwaysShowSpreads)
{
    public readonly uint StackAction = stackAID;
    public readonly uint SpreadAction = spreadAID;
    public int NumFinishedStacks;
    public int NumFinishedSpreads;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        var id = cast.Action.ID;
        if (id == this.StackAction && this.World.Actors.Find(cast.TargetID) is { } stackTarget)
            this.AddStack(stackTarget, this.Module.CastFinishAt(cast));
        else if (id == this.SpreadAction && this.World.Actors.Find(cast.TargetID) is { } spreadTarget)
            this.AddSpread(spreadTarget, this.Module.CastFinishAt(cast));
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        var id = cast.Action.ID;
        if (id == this.StackAction)
        {
            for (var i = 0; i < this.Stacks.Count; ++i)
            {
                if (this.Stacks[i].Target.InstanceID == cast.TargetID)
                {
                    ++this.NumFinishedStacks;
                    this.Stacks.RemoveAt(i);
                    return;
                }
            }
        }
        else if (id == this.SpreadAction)
        {
            for (var i = 0; i < this.Spreads.Count; ++i)
            {
                if (this.Spreads[i].Target.InstanceID == cast.TargetID)
                {
                    ++this.NumFinishedSpreads;
                    this.Spreads.RemoveAt(i);
                    return;
                }
            }
        }
    }
}

public class SpreadFromCastTargets(ModuleBase module, uint aid, float radius) : CastStackSpread(module, default, aid, default, radius);

public class StackWithCastTargets(ModuleBase module, uint aid, float radius, int minStackSize = 2, int maxStackSize = int.MaxValue) : CastStackSpread(module, aid, default, radius, default, minStackSize, maxStackSize);

/// <summary>
/// Stack/spread selected by an overhead icon and resolved by a cast event. Ported from BossmodReborn
/// (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class IconStackSpread(ModuleBase module, uint stackIcon, uint spreadIcon, uint stackAID, uint spreadAID, float stackRadius, float spreadRadius, double activationDelay, int minStackSize = 2, int maxStackSize = int.MaxValue, int maxCasts = 1)
    : UniformStackSpread(module, stackRadius, spreadRadius, minStackSize, maxStackSize)
{
    public readonly uint StackIcon = stackIcon;
    public readonly uint SpreadIcon = spreadIcon;
    public readonly uint StackAction = stackAID;
    public readonly uint SpreadAction = spreadAID;
    public readonly double ActivationDelay = activationDelay;
    public int NumFinishedStacks;
    public int NumFinishedSpreads;
    public readonly int MaxCasts = maxCasts; // for stacks whose final action hits multiple times
    public int CastCounter;

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == this.StackIcon)
            this.AddStack(actor, this.World.FutureTime(this.ActivationDelay));
        else if (iconID == this.SpreadIcon)
            this.AddSpread(actor, this.World.FutureTime(this.ActivationDelay));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        var aid = spell.Action.ID;
        if (aid == this.StackAction && this.StackAction != default)
        {
            if (++this.CastCounter >= this.MaxCasts)
            {
                this.CastCounter = 0;
                if (!this.RemoveByTarget(this.Stacks, spell.MainTargetID) && this.Stacks.Count != 0)
                    this.Stacks.RemoveAt(0); // self-targeted fallback
                ++this.NumFinishedStacks;
            }
        }
        else if (aid == this.SpreadAction && this.SpreadAction != default)
        {
            if (!this.RemoveByTarget(this.Spreads, spell.MainTargetID) && this.Spreads.Count != 0)
                this.Spreads.RemoveAt(0);
            ++this.NumFinishedSpreads;
        }
    }

    private bool RemoveByTarget(List<Stack> list, ulong targetID)
    {
        for (var i = 0; i < list.Count; ++i)
            if (list[i].Target.InstanceID == targetID) { list.RemoveAt(i); return true; }
        return false;
    }

    private bool RemoveByTarget(List<Spread> list, ulong targetID)
    {
        for (var i = 0; i < list.Count; ++i)
            if (list[i].Target.InstanceID == targetID) { list.RemoveAt(i); return true; }
        return false;
    }

    public override void Update()
    {
        for (var i = this.Stacks.Count - 1; i >= 0; --i)
            if (this.Stacks[i].Target.IsDead) this.Stacks.RemoveAt(i);
        for (var i = this.Spreads.Count - 1; i >= 0; --i)
            if (this.Spreads[i].Target.IsDead) this.Spreads.RemoveAt(i);
    }
}

/// <summary>Spread on players who receive a specific icon. Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).</summary>
public class SpreadFromIcon(ModuleBase module, uint icon, uint aid, float radius, double activationDelay) : IconStackSpread(module, default, icon, default, aid, default, radius, activationDelay)
{
    // What Minerva's extractor emits: no resolving cast, default delay.
    public SpreadFromIcon(ModuleBase module, uint icon, float radius, double activationDelay = 5d) : this(module, icon, default, radius, activationDelay) { }
}

/// <summary>Stack on players who receive a specific icon. Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).</summary>
public class StackWithIcon(ModuleBase module, uint icon, uint aid, float radius, double activationDelay, int minStackSize = 2, int maxStackSize = int.MaxValue, int maxCasts = 1)
    : IconStackSpread(module, icon, default, aid, default, radius, default, activationDelay, minStackSize, maxStackSize, maxCasts)
{
    // What Minerva's extractor emits.
    public StackWithIcon(ModuleBase module, uint icon, float radius, double activationDelay = 5d) : this(module, icon, default, radius, activationDelay) { }
}

/// <summary>
/// A donut centred on each marked player, solved by everyone standing inside every inner circle.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class DonutStack(ModuleBase module, uint aid, uint icon, float innerRadius, float outerRadius, double activationDelay, int minStackSize = 2, int maxStackSize = int.MaxValue)
    : UniformStackSpread(module, innerRadius / 3f, default, minStackSize, maxStackSize)
{
    public readonly AOEShapeDonut Donut = new(innerRadius, outerRadius);
    public readonly double ActivationDelay = activationDelay;
    public readonly uint Icon = icon;
    public readonly uint Aid = aid;

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == this.Icon)
            this.AddStack(actor, this.World.FutureTime(this.ActivationDelay));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent cast)
    {
        if (cast.Action.ID != this.Aid)
            return;
        var t = cast.MainTargetID;
        for (var i = 0; i < this.Stacks.Count; ++i)
        {
            if (this.Stacks[i].Target.InstanceID == t)
            {
                this.Stacks.RemoveAt(i);
                return;
            }
        }
        this.Stacks.Clear(); // no match: the donut was self-targeted
    }

    public override void Update()
    {
        for (var i = this.Stacks.Count - 1; i >= 0; --i)
            if (this.Stacks[i].Target.IsDead)
                this.Stacks.RemoveAt(i);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (this.Stacks.Count == 0)
            return;
        // stay inside every other target's inner circle at once
        var forbidden = new List<ShapeDistance>(this.Stacks.Count);
        var radius = this.Donut.InnerRadius * 0.25f;
        foreach (var s in this.Stacks)
            if (s.Target != actor)
                forbidden.Add(new SDInvertedCircle(s.Target.Position, radius));
        if (forbidden.Count != 0)
            hints.AddForbiddenZone(new SDIntersection([.. forbidden]), this.Stacks[0].Activation);
    }

    public override void DrawArenaBackground(int pcSlot, Actor pc)
    {
        foreach (var s in this.Stacks)
            this.Arena.ZoneShape(this.Donut, s.Target.Position, default, Colors.AOE);
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc) { }
}

/// <summary>
/// Stack/spread driven by statuses that resolve on expiry rather than by casts or icons. Ported from
/// BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class StatusStackSpread(ModuleBase module, uint stackSid, uint spreadSid, float stackRadius, float spreadRadius, int minStackSize = 2, int maxStackSize = int.MaxValue, bool raidwideOnResolve = true, bool includeDeadTargets = false)
    : UniformStackSpread(module, stackRadius, spreadRadius, minStackSize, maxStackSize, raidwideOnResolve, includeDeadTargets)
{
    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == stackSid)
            this.AddStack(actor, status.ExpireAt);
        else if (status.ID == spreadSid)
            this.AddSpread(actor, status.ExpireAt);
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == stackSid)
            this.Stacks.Clear();
        else if (status.ID == spreadSid)
            this.Spreads.Clear();
    }
}
