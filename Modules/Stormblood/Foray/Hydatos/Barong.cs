// Eureka Hydatos, Barong (NM, R7.0). Written from one pull of 61s, 2026-12-12 18:02; BossmodReborn has only its name.
//  - Pyroclastic Surge (3.0s): everyone, 40y (6,000 to 8,000 on ours). 1.3s after it lands Barong's Fires appear --
//    one was 1.3y from Miso'rry, so they are dropped on or by players -- and 5.7s after appearing each burns: Burn, 5y
//    round the Fire, no cast bar (23,840 on Miso'rry, dead later of it; 13,870 on Korha). Hit to 4.5y, missed at 6.8y.
//    The Fires do not move. Drawn 6y round each from the moment it appears, due 5.7s later.
//    The second time the Surge hit twice (15014, no cast, 2.2s after the first) with Fires after each.
//  - Lava Dome (3.0s): the sheet's 18y circle; it hit at 19.2y and missed at 20.4y, so 20 (81,492 on a toon just
//    raised; strangers 1,900 to 9,900). A melee toon may stand anywhere up to the middle of the hitbox, and the dodge
//    out of Blistering Roar leaves it 1.7y from the middle, where it stays: from there 20y in 3.0s cannot be run
//    (Korha was hit at 17.2y). The one Dome seen began 1.1s after the second Surge, so the second Surge draws it,
//    4.1s ahead. One sample: if the second Surge is not always followed by the Dome, this costs a run out for nothing.
//    The middle also gets a small pull outward (a goal ring from 6y out), so a dodge prefers to land out there.
//  - Mark of the Beast (3.0s, a third of a circle, 12y from the middle) and Blistering Roar (3.5s, a line 40 long and
//    20 wide from the middle): seen once each, hitting one stranger; shapes from the sheet.
//  - Blaze Spikes (15017, 3.0s, on itself): 0.8s after the cast Barong has status 197 and keeps it until it dies (39s
//    both times, never seen to wear off). While it is up every weaponskill a physical job lands on Barong costs the
//    attacker HP: 8,000 to 9,000 a hit on Saar, Grakur and Miso'rry (a quarter of their HP, every 2.4s), 3,500 on
//    Korha; the casters and the healer take nothing. Missed in the first pull because it is no cast event of
//    Barong's. Second pull, 21:13: Miso'rry died of it outright, Saar and Grakur were at 7,000 when the next Surge
//    came. So while it is up a tank, melee or physical ranged toon under 80% HP has Barong forbidden; above that it
//    hits. A party at level takes far less a hit and is hardly held. Third pull, 23:13, the hold live: Saar and
//    Grakur dropped Barong within 0.2s of going under 80% and took it back when healed; nobody died in 95s.
//  - Past 74s (seen once, 23:13): Volcanic Glow (15023, 3.0s, on itself) puts a second "Barong" (0x2789, R0.5) on
//    the floor 10y from the first, and 4s later that one casts Volcanic Glow (15021, 7.0s). It hits everyone within
//    30y, harder the nearer: 17,561 at 7.7y, 10,108 at 13.5y, 2,756 at 18.3y, about 1,750 from 24y to 30y. The sheet
//    calls it 31y round the caster, which the guess does not draw (30y and over). Drawn as 18y round it: past that it
//    is a scratch, and 20y would leave no melee spot on Barong's far side.
//  - Encinder (15012, 4.0s): everyone, 7,700 to 9,200. Pyroclastic Flow (15019, 6.0s, 6y on a spot under Barong)
//    hit nobody and is the guess's.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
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
