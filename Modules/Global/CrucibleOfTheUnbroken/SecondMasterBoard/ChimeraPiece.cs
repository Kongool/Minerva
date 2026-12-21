// Chimera Piece, Second Master Board (elite). Hand-written from one recorded pull and the Action sheet.
// Each breath is a 240-degree cone along the helper's cast rotation: the Ram's 120 degrees to the boss's right, the
// Dragon's 120 to its left, the Lion's straight ahead. Each Roar comes with a breath: the Ram's a 12y circle, the
// Dragon's an 8-40 donut.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Global.CrucibleOfTheUnbroken.SecondMasterBoard.ChimeraPiece;

public enum OID : uint
{
    ChimeraPiece = 0x4CFC, // R3.700
    Helper = 0x233C,
    BallLightning = 0x4CFD, // R1.000, from Cacophony: chases one target and explodes on it
    RamsKeeperIce = 0x1EC102, // EventObj: the ice puddle the Ram's Keeper leaves where it was dropped
}

public enum AID : uint
{
    AutoAttack = 49680, // ChimeraPiece->player/pet, no cast, single-target
    ToxicTantrum = 49332, // ChimeraPiece->self, 5.0s cast, raidwide plus a cleansable poison

    RamsRoarVisual = 49309, // ChimeraPiece->self, 6.0s cast, single-target (with the Ram's breath)
    RamsRoarVisual2 = 49310, // ChimeraPiece->self, 6.0s cast, single-target (not seen)
    RamsRoarVisual3 = 49311, // ChimeraPiece->self, 6.0s cast, single-target (not seen)
    DragonsRoarVisual = 49312, // ChimeraPiece->self, 6.0s cast, single-target (with the Ram's breath)
    DragonsRoarVisual2 = 49313, // ChimeraPiece->self, 6.0s cast, single-target (with the Dragon's breath)
    DragonsRoarVisual3 = 49314, // ChimeraPiece->self, 6.0s cast, single-target (not seen)
    RamsRoar = 49315, // Helper->self, 7.0s cast, range 12 circle
    DragonsRoar = 49316, // Helper->self, 7.0s cast, range 8-40 donut
    RamsBreath = 49300, // Helper->self, 7.0s cast, range 60 240-degree cone, centred at the boss's facing -120
    DragonsBreath = 49302, // Helper->self, 7.0s cast, range 60 240-degree cone, centred at facing +120
    LionsBreath = 49304, // Helper->self, 7.0s cast, range 60 240-degree cone, centred at facing (not seen)

    RushingRoarRam = 49323, // ChimeraPiece->self, 5.9s cast, single-target: dash, then the Ram's breath (not seen)
    RushingRoarDragon = 49324, // ChimeraPiece->self, 5.9s cast, single-target: dash, then the Dragon's breath
    RushingRoarLion = 49325, // ChimeraPiece->self, 5.9s cast, single-target: dash, then the Lion's breath
    RushingRoarDash = 49322, // ChimeraPiece->tethered player, no cast, single-target; the boss then faces them
    RamsBreathRushVisual = 49326, // ChimeraPiece->self, 0.5s cast, single-target
    RamsBreathRush = 49327, // Helper->self, 1.5s cast, range 60 240-degree cone (not seen)
    DragonsBreathRushVisual = 49328, // ChimeraPiece->self, 0.5s cast, single-target
    DragonsBreathRush = 49329, // Helper->self, 1.5s cast, range 60 240-degree cone
    LionsBreathRushVisual = 49330, // ChimeraPiece->self, 0.5s cast, single-target
    LionsBreathRush = 49331, // Helper->self, 1.5s cast, range 60 240-degree cone

    Cacophony = 49317, // ChimeraPiece->self, 3.0s cast, single-target: a Ball Lightning appears 0.9s later
    ChaoticChorus = 49318, // BallLightning->self, no cast, range 6 circle, on reaching its target

    RamsKeeperVisual = 49319, // ChimeraPiece->location, 4.0s cast, single-target
    RamsKeeper = 49320, // Helper->location, 4.5s cast, range 6 circle, where the marked player stood
}

public enum SID : uint
{
    DeepFreeze = 3519, // from the Ram's Keeper ice: 10s frozen in place
}

public enum IconID : uint
{
    RamsKeeper = 669, // player: the Ram's Keeper is dropped where they stand 4.5-4.8s later
}

public enum TetherID : uint
{
    RushingRoar = 57, // ChimeraPiece->player, until the dash: the slack form of the stretch tether
    RushingRoarStretched = 1, // the same tether pulled taut
}

sealed class ToxicTantrum(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.ToxicTantrum);

/// <summary>
/// Rushing Roar's dash hits the tethered player hard unless the tether is pulled taut. The distance and the time are
/// BossmodReborn's. While the player is Covered the familiar takes the dash, so nobody is sent out then.
/// </summary>
sealed class RushingRoarTether(ModuleBase module) : Components.StretchTetherDuo(module, 16f, 5.8d, (uint)TetherID.RushingRoar, (uint)TetherID.RushingRoarStretched)
{
    private const uint Covered = 2413; // on the player while the familiar covers them

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (actor.FindStatus(Covered) == null)
            base.AddAIHints(slot, actor, assignment, hints);
    }
}
sealed class RamsRoar(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RamsRoar, 12f);
sealed class DragonsRoar(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DragonsRoar, new AOEShapeDonut(8f, 40f));
sealed class Breaths(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.RamsBreath, (uint)AID.DragonsBreath, (uint)AID.LionsBreath,
    (uint)AID.RamsBreathRush, (uint)AID.DragonsBreathRush, (uint)AID.LionsBreathRush], new AOEShapeCone(60f, 120f.Degrees()));
sealed class RamsKeeper(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RamsKeeper, 6f);

/// <summary>
/// Rushing Roar: the boss dashes at the tethered player, then breathes along the way it now faces. The breath's own
/// cast bar gives 1.4s, too little to get round the boss, so the cone is drawn from the dash, 3.5s ahead.
/// </summary>
sealed class RushingBreath(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.RushingRoarDash)
{
    private static readonly AOEShapeCone cone = new(60f, 120f.Degrees());
    private const double DashToBreath = 3.4d;
    private readonly List<AOEInstance> aoes = [];
    private Angle? offset;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(aoes);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.RushingRoarRam:
                offset = (-120f).Degrees();
                break;
            case (uint)AID.RushingRoarDragon:
                offset = 120f.Degrees();
                break;
            case (uint)AID.RushingRoarLion:
                offset = default(Angle);
                break;
            case (uint)AID.RamsBreathRush or (uint)AID.DragonsBreathRush or (uint)AID.LionsBreathRush:
                aoes.Clear();
                break;
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID != (uint)AID.RushingRoarDash || offset is not { } o)
            return;
        aoes.Clear();
        aoes.Add(new(cone, caster.Position, spell.Rotation + o, World.FutureTime(DashToBreath)));
        offset = null;
    }

    public override void Update() => aoes.RemoveAll(a => a.Activation < World.FutureTime(-2d));
}

/// <summary>
/// Cacophony's Ball Lightning sits still for about 5s, then rushes its target and explodes for 6y with no cast bar.
/// BossmodReborn forbids the ground ahead of the orb's facing, which is not where it goes: the lane is drawn to its
/// target. A player it chases is kept out of the orb's reach plus one second of its rush.
/// </summary>
sealed class BallLightning(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.ChaoticChorus)
{
    private const float Blast = 6f;
    private const float RushPerSecond = 5f;
    private static readonly AOEShapeCircle circle = new(Blast);
    private readonly List<Actor> orbs = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (orbs.Count == 0)
            return [];
        var aoes = new AOEInstance[orbs.Count];
        for (var i = 0; i < orbs.Count; ++i)
            aoes[i] = new(circle, orbs[i].Position);
        return aoes;
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.BallLightning)
            orbs.Add(actor);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.ChaoticChorus)
            orbs.Remove(caster);
    }

    public override void OnActorDestroyed(Actor actor) => orbs.Remove(actor);

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var orb in orbs)
        {
            hints.AddForbiddenZone(new SDCircle(orb.Position, Blast));
            if (World.Actors.Find(orb.TargetID) is not { } target || target == orb)
                continue;
            var lane = target.Position - orb.Position;
            if (lane.LengthSq() < 0.01f)
                continue;
            if (target == actor)
            {
                hints.AddForbiddenZone(new SDCapsule(orb.Position, lane, Math.Min(lane.Length(), RushPerSecond), Blast));
            }
            else
            {
                hints.AddForbiddenZone(new SDCapsule(orb.Position, lane, lane.Length(), Blast));
                hints.AddForbiddenZone(new SDCircle(target.Position, Blast));
            }
        }
    }
}

/// <summary>
/// The Ram's Keeper drops a 6y circle on the marked player, and an ice puddle stays there for 25s and grows. While
/// marked, the player is asked to stand within 5y of the wall and 15y or more from the boss.
/// </summary>
sealed class RamsKeeperBait(ModuleBase module) : ModuleComponent(module)
{
    private const float WallBand = 15f; // the floor is a 20y circle
    private const float AwayFromBoss = 15f;
    private ulong marked;
    private DateTime expires;

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.RamsKeeper)
        {
            marked = actor.InstanceID;
            expires = World.FutureTime(8d);
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.RamsKeeper)
            marked = 0;
    }

    private bool IsMarked(Actor actor) => actor.InstanceID == marked && World.CurrentTime <= expires;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (!IsMarked(actor))
            return;
        // The far ring forbids nothing reachable: it makes the union a stand-here instruction, where the dodge would
        // ignore a bounded zone at MaxValue.
        hints.AddForbiddenZone(new SDUnion([new SDCircle(Module.Center, WallBand), new SDCircle(Module.PrimaryActor.Position, AwayFromBoss),
            new SDInvertedCircle(Module.Center, 1000f)]), DateTime.MaxValue);
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (IsMarked(actor))
            hints.Add("Drop the ice at the wall, away from Chimera");
    }
}

/// <summary>
/// The Ram's Keeper's ice puddle grows, and touching it is Deep Freeze: 10s unable to move or act. One measurement
/// fits two growth rates, so the drawn radius takes whichever is bigger, 1.5s ahead, up to the whole floor.
/// </summary>
sealed class RamsKeeperIce(ModuleBase module) : Components.GenericAOEs(module)
{
    private const float StartRadius = 6f;
    private const float MaxRadius = 20f;
    private const double Lead = 1.5d;
    private readonly List<(Actor Ice, DateTime Spawned)> puddles = [];

    public static float RadiusAt(double secondsSinceSpawn)
    {
        var t = (float)secondsSinceSpawn;
        return Math.Min(MaxRadius, StartRadius + Math.Max(0.55f * t, 1.0f * (t - 5.8f)));
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (puddles.Count == 0)
            return [];
        var aoes = new AOEInstance[puddles.Count];
        for (var i = 0; i < puddles.Count; ++i)
        {
            var (ice, spawned) = puddles[i];
            aoes[i] = new(new AOEShapeCircle(RadiusAt((World.CurrentTime - spawned).TotalSeconds + Lead)), ice.Position);
        }
        return aoes;
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.RamsKeeperIce)
            puddles.Add((actor, World.CurrentTime));
    }

    public override void OnActorDestroyed(Actor actor) => puddles.RemoveAll(p => p.Ice == actor);

    // The growing circle alone walks the player out a step at a time, until a Roar leaves only ground inside it.
    // So the player is also asked to stand clear of where it ends up, at once.
    private const float ClearOfCap = MaxRadius + 1f;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (puddles.Count == 0)
            return;

        var shapes = new ShapeDistance[puddles.Count + 1];
        for (var i = 0; i < puddles.Count; ++i)
            shapes[i] = new SDCircle(puddles[i].Ice.Position, ClearOfCap);
        // Far ground is forbidden too, so the union reads as a stand-here instruction (see RamsKeeperBait).
        shapes[^1] = new SDInvertedCircle(Module.Center, 1000f);
        hints.AddForbiddenZone(new SDUnion(shapes), DateTime.MaxValue);
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var (ice, _) in puddles)
            Arena.AddCircle(ice.Position, MaxRadius, Colors.Danger);
    }
}

sealed class ChimeraPieceStates : StateMachineBuilder
{
    public ChimeraPieceStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ToxicTantrum>()
            .ActivateOnEnter<RamsRoar>()
            .ActivateOnEnter<DragonsRoar>()
            .ActivateOnEnter<Breaths>()
            .ActivateOnEnter<RushingBreath>()
            .ActivateOnEnter<RushingRoarTether>()
            .ActivateOnEnter<BallLightning>()
            .ActivateOnEnter<RamsKeeper>()
            .ActivateOnEnter<RamsKeeperBait>()
            .ActivateOnEnter<RamsKeeperIce>();
    }
}

[ModuleInfo(CFCID = 1092u, NameID = 14663u, PrimaryActorOID = (uint)OID.ChimeraPiece, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva (from recordings)")]
public sealed class ChimeraPiece(WorldState ws, Actor primary) : ModuleBase(ws, primary, new(120f, -420f), new ArenaBoundsCircle(20f))
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.BallLightning));
    }

    private readonly string[] _prePullHints = [
        "Breaths cover 240 degrees: Ram to the right, Dragon to the left, Lion in front; Ram's Roar is out, Dragon's Roar is in",
        "Drop the Ram's Keeper ice at the wall away from Chimera; it grows and freezes",
        "Keep away from the Ball Lightning: it chases one target and explodes",
    ];

    public override string[] PrePullHints => _prePullHints;
}
