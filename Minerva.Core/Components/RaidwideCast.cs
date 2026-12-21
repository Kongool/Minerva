namespace Minerva.Components;

/// <summary>A raid-wide advisory while any of the given casts is in progress: unavoidable party damage with no dodge.</summary>
public class RaidwideCasts(ModuleBase module, uint[] aids, string hint = "Raidwide") : ModuleComponent(module)
{
    public readonly uint[] AIDs = aids;
    public readonly string Hint = hint;
    protected int active;

    /// <summary>Who is currently casting one of the watched actions.</summary>
    public readonly List<Actor> Casters = [];

    /// <summary>BossmodReborn's name for the watched action: the first of <see cref="AIDs"/>.</summary>
    public uint WatchedAction => this.AIDs.Length != 0 ? this.AIDs[0] : 0u;

    /// <summary>Read off <see cref="Casters"/> rather than the <c>active</c> counter, which a subclass can nudge.</summary>
    public bool Active => this.Casters.Count != 0;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.AIDs, cast.Action.ID) >= 0)
        {
            this.active++;
            this.Casters.Add(caster);
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.AIDs, cast.Action.ID) >= 0)
            this.Casters.Remove(caster);
        if (Array.IndexOf(this.AIDs, cast.Action.ID) >= 0 && this.active > 0)
            this.active--;
    }

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (this.active > 0)
            hints.Add(this.Hint);
    }

    // Predicted raidwide damage on the whole party, as BossmodReborn's RaidwideCast records it.
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var caster in this.Casters)
            if (caster.CastInfo is { } cast)
                hints.AddPredictedDamage(this.Raid.WithSlot().Mask(), this.Module.CastFinishAt(cast), AIHints.PredictedDamageType.Raidwide, cast.Action.ID);
    }
}

/// <summary>Single-AID convenience form of <see cref="RaidwideCasts"/>.</summary>
public class RaidwideCast(ModuleBase module, uint aid, string hint = "Raidwide") : RaidwideCasts(module, [aid], hint);

/// <summary>
/// Unavoidable instant raidwide expected at <see cref="Activation"/>.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class RaidwideInstant(ModuleBase module, uint aid, double delay = default, string hint = "Raidwide") : CastCounter(module, aid)
{
    public readonly double Delay = delay;
    public readonly string Hint = hint;
    public DateTime Activation; // default if inactive, otherwise expected resolve time

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (this.Activation != default && this.Hint.Length > 0)
            hints.Add(this.Hint);
    }

    /// <summary>The action that announces the raidwide: the visual cast where there is one, else the hit.</summary>
    protected virtual uint AnnouncingAction => this.WatchedAction;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (this.Activation != default)
            hints.AddPredictedDamage(this.Raid.WithSlot().Mask(), this.Activation, AIHints.PredictedDamageType.Raidwide, this.AnnouncingAction);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == this.WatchedAction)
        {
            ++this.NumCasts;
            this.Activation = default;
        }
    }
}

/// <summary>
/// Raidwide telegraphed by a visual cast that resolves as an instant AOE <paramref name="delay"/> later.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class RaidwideCastDelay(ModuleBase module, uint actionVisual, uint actionAOE, double delay, string hint = "Raidwide") : RaidwideInstant(module, actionAOE, delay, hint)
{
    public readonly uint ActionVisual = actionVisual;

    protected override uint AnnouncingAction => this.ActionVisual;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == this.ActionVisual)
            this.Activation = this.Module.CastFinishAt(cast, (float)this.Delay);
    }
}

/// <summary>A <see cref="RaidwideCastDelay"/> keyed off several visual/AOE action pairs.</summary>
public class RaidwideCastsDelay(ModuleBase module, uint[] aidsVisual, uint[] aidsAOE, double delay, string hint = "Raidwide") : RaidwideCastDelay(module, default, default, delay, hint)
{
    private readonly uint[] AIDsVisual = aidsVisual;
    private readonly uint[] AIDsAOE = aidsAOE;
    private uint visual;

    protected override uint AnnouncingAction => this.visual;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.AIDsVisual, cast.Action.ID) >= 0)
        {
            this.Activation = this.Module.CastFinishAt(cast, (float)this.Delay);
            this.visual = cast.Action.ID;
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (Array.IndexOf(this.AIDsAOE, spell.Action.ID) >= 0)
        {
            ++this.NumCasts;
            this.Activation = default;
        }
    }
}

/// <summary>A hint while a specific cast is up, such as an interruptible or tankbuster cue.</summary>
public class CastHint(ModuleBase module, uint aid, string hint, bool showCastTimeLeft = false) : CastCounter(module, aid)
{
    public readonly string Hint = hint;

    /// <summary>Actors currently casting the watched action.</summary>
    public readonly List<Actor> Casters = [];

    protected int active => this.Casters.Count;

    public bool Active => this.Casters.Count != 0;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == this.WatchedAction)
            this.Casters.Add(caster);
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == this.WatchedAction)
            this.Casters.Remove(caster);
    }

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (this.Casters.Count > 0)
            hints.Add(this.Hint);
    }

    /// <summary>What this cast does to whoever it lands on, or <c>None</c> to record nothing.</summary>
    protected virtual AIHints.PredictedDamageType DamageType => AIHints.PredictedDamageType.None;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (this.DamageType == AIHints.PredictedDamageType.None)
            return;

        // The target's party slot goes in the mask: a tank swap is decided from who the buster lands on.
        foreach (var caster in this.Casters)
        {
            var cast = caster.CastInfo;
            if (cast == null)
                continue;
            var target = this.Raid.FindSlot(cast.TargetID);
            var mask = target >= 0 ? new BitMask().WithBit(target) : default;
            hints.AddPredictedDamage(mask, this.Module.CastFinishAt(cast), this.DamageType, cast.Action.ID);
        }
    }
}

/// <summary>Multi-AID form of <see cref="CastHint"/>.</summary>
public class CastHints(ModuleBase module, uint[] aids, string hint, bool showCastTimeLeft = false) : CastCounterMulti(module, aids)
{
    /// <summary>BMR-compatible alias for the inherited <see cref="CastCounterMulti.WatchedActions"/>.</summary>
    public uint[] AIDs => this.WatchedActions;

    public readonly string Hint = hint;
    protected int active;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.AIDs, cast.Action.ID) >= 0)
            this.active++;
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.AIDs, cast.Action.ID) >= 0 && this.active > 0)
            this.active--;
    }

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (this.active > 0)
            hints.Add(this.Hint);
    }
}

/// <summary>
/// Advises interrupting/stunning a specific cast while it is in progress. Ported from BossmodReborn's
/// CastInterruptHint (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class CastInterruptHint(ModuleBase module, uint aid, bool canBeInterrupted = true, bool canBeStunned = false, string hintExtra = "", bool showNameInHint = false) : CastHint(module, aid, BuildHint(canBeInterrupted, canBeStunned, hintExtra))
{
    public readonly bool CanBeInterrupted = canBeInterrupted;
    public readonly bool CanBeStunned = canBeStunned;

    // Marks the caster for a rotation plugin to interrupt or stun, as BossmodReborn's does.
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        foreach (var caster in this.Casters)
        {
            if (hints.FindEnemy(caster) is { } e)
            {
                e.ShouldBeInterrupted |= this.CanBeInterrupted;
                e.ShouldBeStunned |= this.CanBeStunned;
            }
        }
    }
    public readonly bool ShowNameInHint = showNameInHint;

    private static string BuildHint(bool canBeInterrupted, bool canBeStunned, string hintExtra)
    {
        var verbs = (canBeInterrupted, canBeStunned) switch
        {
            (true, true) => "Interrupt or stun!",
            (true, false) => "Interrupt!",
            (false, true) => "Stun!",
            _ => "Interruptible"
        };
        return hintExtra.Length > 0 ? $"{verbs} ({hintExtra})" : verbs;
    }
}

/// <summary>A single-target cast cue (e.g. a tankbuster). Mirrors BMR's <c>SingleTargetCast</c>.</summary>
public class SingleTargetCast(ModuleBase module, uint aid, string hint = "Tankbuster") : CastHint(module, aid, hint)
{
    protected override AIHints.PredictedDamageType DamageType => AIHints.PredictedDamageType.Tankbuster;
}

/// <summary>Single-target cue telegraphed by a visual cast that resolves as an instant hit later.
/// Mirrors BMR's <c>SingleTargetCastDelay</c> (BSD-3); Minerva shows the hint while the visual cast is up.</summary>
public class SingleTargetCastDelay(ModuleBase module, uint actionVisual, uint actionAOE, double delay, string hint = "Tankbuster") : CastHint(module, actionVisual, hint)
{
    protected override AIHints.PredictedDamageType DamageType => AIHints.PredictedDamageType.Tankbuster;

    public readonly uint ActionAOE = actionAOE;
    public readonly double Delay = delay;
}

/// <summary>Delayable single-target cast cue. Mirrors BMR's <c>SingleTargetDelayableCast</c> (BSD-3).</summary>
public class SingleTargetDelayableCast(ModuleBase module, uint aid, string hint = "Tankbuster") : SingleTargetCastDelay(module, aid, aid, default, hint);

/// <summary>Multi-AID form of <see cref="SingleTargetDelayableCast"/>. Mirrors BMR's <c>SingleTargetDelayableCasts</c> (BSD-3).</summary>
public class SingleTargetDelayableCasts(ModuleBase module, uint[] aids, string hint = "Tankbuster") : CastHints(module, aids, hint);

/// <summary>
/// Unavoidable single-target damage initiated by some custom condition and landing after a delay.
/// Subclasses fill <see cref="Targets"/>. Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class SingleTargetInstant(ModuleBase module, uint aid, double delay = default, string hint = "Tankbuster", AIHints.PredictedDamageType damageType = AIHints.PredictedDamageType.Tankbuster) : CastCounter(module, aid)
{
    public readonly double Delay = delay; // from the visual cast's end to the cast event
    public readonly string Hint = hint;
    public readonly List<(int slot, DateTime activation, ulong instanceID, Actor caster, Actor target)> Targets = [];

    public override void AddGlobalHints(GlobalHints hints)
    {
        if (this.Targets.Count != 0 && this.Hint.Length != 0)
            hints.Add(this.Hint);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var t in this.Targets)
            hints.AddPredictedDamage(new BitMask().WithBit(t.slot), t.activation, damageType, this.WatchedAction);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent cast)
    {
        if (cast.Action.ID != this.WatchedAction)
            return;
        ++this.NumCasts;
        var id = cast.MainTargetID;
        for (var i = 0; i < this.Targets.Count; ++i)
        {
            if (this.Targets[i].instanceID == id)
            {
                this.Targets.RemoveAt(i);
                return;
            }
        }
    }
}

/// <summary>Multi-AID form of <see cref="SingleTargetCast"/>. Ported from BossmodReborn (BSD-3).</summary>
public class SingleTargetCasts(ModuleBase module, uint[] aids, string hint = "Tankbuster") : SingleTargetCast(module, default, hint)
{
    private readonly uint[] aids = aids;

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.aids, cast.Action.ID) >= 0)
            this.Casters.Add(caster);
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (Array.IndexOf(this.aids, cast.Action.ID) >= 0)
            this.Casters.Remove(caster);
    }
}

/// <summary>
/// Unavoidable instant single-target damage announced by a (usually visual-only) cast event.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class SingleTargetEventDelay(ModuleBase module, uint actionVisual, uint actionAOE, double delay, string hint = "Tankbuster") : SingleTargetInstant(module, actionAOE, delay, hint)
{
    public uint ActionVisual = actionVisual;

    public override void OnEventCast(Actor caster, ActorCastEvent cast)
    {
        base.OnEventCast(caster, cast);
        if (cast.Action.ID != this.ActionVisual)
            return;
        // a self-targeted visual actually lands on the caster's main target
        var target = cast.MainTargetID != caster.InstanceID ? cast.MainTargetID : caster.TargetID;
        if (this.World.Actors.Find(target) is { } t)
            this.Targets.Add((this.World.Party.FindSlot(target), this.World.FutureTime(this.Delay), target, caster, t));
    }
}

/// <summary>
/// Unavoidable instant raidwide announced by an NPC yell. Inert: Minerva has no NpcYell packet hook yet, so
/// <see cref="OnActorNpcYell"/> never fires. Ported from BossmodReborn (BSD-3).
/// </summary>
public class RaidwideAfterNPCYell(ModuleBase module, uint aid, uint npcYellID, double delay, string hint = "Raidwide") : RaidwideInstant(module, aid, delay, hint)
{
    public uint NPCYellID = npcYellID;

    public override void OnActorNpcYell(Actor actor, ushort id)
    {
        if (id == this.NPCYellID)
            this.Activation = this.World.FutureTime(this.Delay);
    }
}
