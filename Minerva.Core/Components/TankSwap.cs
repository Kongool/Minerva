namespace Minerva.Components;

/// <summary>
/// Multi-hit tankbuster forcing a tank swap: later hits follow whoever the boss is targeting.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). The main target stands in for the
/// resolved victim, which Minerva's events do not carry.
/// </summary>
public class TankSwap(ModuleBase module, uint bossCast, uint firstCast, uint subsequentHit, double delay1, double delay2, AOEShape? shape = null, bool centerAtTarget = false)
    : GenericBaitAway(module, centerAtTarget: centerAtTarget, tankbuster: true)
{
    public TankSwap(ModuleBase module, uint bossCast, uint firstCast, uint subsequentHit, double delay1, double delay2, float radius, bool centerAtTarget = true)
        : this(module, bossCast, firstCast, subsequentHit, delay1, delay2, new AOEShapeCircle(radius), centerAtTarget) { }

    protected Actor? Source;
    protected ulong PrevTarget; // before the first cast this is the first hit's target
    public readonly AOEShape? Shape = shape;
    public readonly double Delay1 = delay1;
    public readonly double Delay2 = delay2;
    public readonly uint BossCast = bossCast;
    public readonly uint FirstCast = firstCast;
    public readonly uint SubsequentHit = subsequentHit;

    public override void Update()
    {
        if (this.Source == null || this.Shape == null)
            return;
        var count = this.CurrentBaits.Count;
        if (count == 0 || this.World.Actors.Find(this.Source.TargetID) is not { } t)
            return;
        // re-point the pending hit at whoever currently holds aggro
        if (count == 1 && this.NumCasts == 1)
            this.CurrentBaits.Ref(0).Target = t;
        else if (count == 2)
            this.CurrentBaits.Ref(1).Target = t;
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (this.SwapNeeded)
            hints.Add(this.PrevTarget != actor.InstanceID ? "Provoke!" : "Pass aggro!");
        base.AddHints(slot, actor, hints);
    }

    /// <summary>The boss is still aimed at the tank it just hit, so the next hit lands on the same one.</summary>
    private bool SwapNeeded => this.Source?.TargetID == this.PrevTarget && this.PrevTarget != 0uL;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);

        // Something driving two tanks must be told which one hands over: the tank the boss is still pointed at.
        if (!this.SwapNeeded)
            return;

        hints.TankSwapCurrentTank = this.PrevTarget;

        var soonest = DateTime.MaxValue;
        foreach (var b in this.CurrentBaits)
            if (b.Activation != default && b.Activation < soonest)
                soonest = b.Activation;
        hints.TankSwapBy = soonest == DateTime.MaxValue ? default : soonest;
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        var id = cast.Action.ID;
        if (id == this.BossCast)
        {
            this.Source = caster;
            if (this.Shape != null && this.World.Actors.Find(caster.TargetID) is { } t)
            {
                this.CurrentBaits.Add(new Bait(caster, t, this.Shape, this.Module.CastFinishAt(cast, this.Delay1)));
                this.CurrentBaits.Add(new Bait(caster, t, this.Shape, this.Module.CastFinishAt(cast, this.Delay2)));
            }
        }
        else if (id == this.FirstCast)
        {
            this.NumCasts = 0;
            this.PrevTarget = cast.TargetID;
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent cast)
    {
        var id = cast.Action.ID;
        if (id != this.FirstCast && id != this.SubsequentHit)
            return;
        ++this.NumCasts;
        this.PrevTarget = cast.MainTargetID;
        if (this.CurrentBaits.Count != 0)
            this.CurrentBaits.RemoveAt(0);
    }
}
