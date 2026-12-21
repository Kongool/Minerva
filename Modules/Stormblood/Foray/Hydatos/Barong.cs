// Eureka Hydatos, Barong (NM). Hand-written from one pull; BossmodReborn has only its name.
// Lava Dome is 18y on the sheet, 20y measured. A melee toon in the middle of the hitbox cannot outrun it, so the second
// Pyroclastic Surge draws it 4.1s ahead (seen once) and a goal ring keeps toons out of the middle.
// Blaze Spikes (status 197) costs a physical attacker HP for every hit: Barong is forbidden to them under 80% HP.
// Volcanic Glow is 31y on the sheet but a scratch past 18y, so 18y is drawn.
// Burn has no cast bar: 6y round each Fire, 5.7s after it appears.
using System;
using System.Collections.Generic;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Barong;

public enum OID : uint
{
    Boss = 0x2746, // R7.0
    BarongsFire = 0x2775, // R1.5
    VolcanicGlowSource = 0x2789 // R0.5, named Barong
}

public enum AID : uint
{
    AutoAttack = 14928, // Boss->player, no cast, single-target
    MarkOfTheBeast = 15008, // Boss->self, 3.0s cast, range 12 120-degree cone
    BlisteringRoar = 15010, // Boss->self, 3.5s cast, range 40 width 20 rect
    PyroclasticSurge = 15013, // Boss->self, 3.0s cast, range 40 circle
    PyroclasticSurgeAgain = 15014, // Boss->self, no cast, range 40 circle
    LavaDome = 15015, // Boss->self, 3.0s cast, range 18 circle (hit at 19.2)
    Burn = 15016, // BarongsFire->self, no cast, range 5 circle, 5.7s after the Fire appears
    BlazeSpikes = 15017, // Boss->self, 3.0s cast, single-target; status 197 lands 0.8s after it
    Encinder = 15012, // Boss->self, 4.0s cast, everyone
    VolcanicGlow = 15021, // VolcanicGlowSource->self, 7.0s cast, 31y on the sheet; worth dodging inside 18y
    VolcanicGlowVisual = 15023 // Boss->self, 3.0s cast, single-target; the source appears 1.1s into it
}

public enum SID : uint
{
    BlazeSpikes = 197 // Boss->Boss, extra=0x64; a physical hit on Barong hurts the attacker
}

sealed class MarkOfTheBeast(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MarkOfTheBeast, new AOEShapeCone(12f, 60f.Degrees()));
sealed class BlisteringRoar(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BlisteringRoar, new AOEShapeRect(40f, 10f));
sealed class PyroclasticSurge(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.PyroclasticSurge);
sealed class LavaDome(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.LavaDome, 20f);
sealed class VolcanicGlow(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.VolcanicGlow, 18f);
sealed class Encinder(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.Encinder);

sealed class BlazeSpikes(ModuleBase module) : Components.GenericInvincible(module, "Blaze Spikes: every hit on Barong costs HP", AIHints.Enemy.PriorityForbidden)
{
    private const float SafeHp = 0.8f; // one hit took up to 38% off ours, and a Surge can follow

    private readonly Actor[] boss = [module.PrimaryActor];
    private bool up;

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (actor == Module.PrimaryActor && status.ID == (uint)SID.BlazeSpikes)
            up = true;
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (actor == Module.PrimaryActor && status.ID == (uint)SID.BlazeSpikes)
            up = false;
    }

    protected override ReadOnlySpan<Actor> ForbiddenTargets(int slot, Actor actor)
        => up && actor.Class.GetClassCategory() is ClassCategory.Tank or ClassCategory.Melee or ClassCategory.PhysRanged
            && actor.HPMP.CurHP < actor.HPMP.MaxHP * SafeHp ? boss : [];
}

sealed class LavaDomeAhead(ModuleBase module) : Components.GenericAOEs(module)
{
    private const double SurgeToDome = 4.1d; // 1.08s to the cast, 3.06s of cast
    private const float InnerRing = 6f;

    private static readonly AOEShapeCircle Shape = new(20f);
    private AOEInstance[] aoe = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (aoe.Length != 0 && (World.CurrentTime - aoe[0].Activation).TotalSeconds > 1d)
            aoe = []; // no Dome came
        return aoe;
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.PyroclasticSurgeAgain)
            aoe = [new(Shape, caster.Position, default, World.FutureTime(SurgeToDome))];
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.LavaDome)
            aoe = []; // the cast draws it from here
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        var boss = Module.PrimaryActor;
        hints.GoalZones.Add(AIHints.GoalDonut(boss.Position, InnerRing, boss.HitboxRadius + 3f));
    }
}

sealed class Burn(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.Burn)
{
    private const double AppearToBurn = 5.7d;
    private const double GivenUp = 2d; // a Fire that burned nobody leaves no event

    private static readonly AOEShapeCircle Shape = new(6f);
    private readonly List<AOEInstance> fires = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        fires.RemoveAll(f => (World.CurrentTime - f.Activation).TotalSeconds > GivenUp);
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fires);
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.BarongsFire)
            fires.Add(new(Shape, actor.Position, default, World.FutureTime(AppearToBurn), actorID: actor.InstanceID));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.Burn)
            fires.RemoveAll(f => f.ActorID == caster.InstanceID);
    }
}

sealed class BarongStates : StateMachineBuilder
{
    public BarongStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BlazeSpikes>()
            .ActivateOnEnter<MarkOfTheBeast>()
            .ActivateOnEnter<BlisteringRoar>()
            .ActivateOnEnter<PyroclasticSurge>()
            .ActivateOnEnter<LavaDome>()
            .ActivateOnEnter<VolcanicGlow>()
            .ActivateOnEnter<Encinder>()
            .ActivateOnEnter<LavaDomeAhead>()
            .ActivateOnEnter<Burn>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 7965u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Barong(WorldState ws, Actor primary) : EurekaNM(ws, primary);
