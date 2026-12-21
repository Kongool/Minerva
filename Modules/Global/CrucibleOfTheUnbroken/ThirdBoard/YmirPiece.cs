// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Global.CrucibleOfTheUnbroken.ThirdBoard.YmirPiece;

public enum OID : uint
{
    YmirPiece = 0x4C93,
    Helper = 0x233C,
    SahaginPiece = 0x4C95, // R2.000, x1
    YmirShell = 0x4C94, // R2.000, x1, Part type
}

public enum AID : uint
{
    // Sahagin
    AutoAttackWater = 48626, // 4C95->player, no cast, single-target
    SahaginTeleport = 48484, // SahaginPiece->location, no cast, single-target
    WaterIIBoss = 48482, // 4C95->self, 3.0s cast, single-target
    WaterII = 48483, // Helper->location, 3.0s cast, range 6 circle
    TsunamiBoss = 48480, // 4C95->self, 8.0s cast, single-target
    Tsunami = 48481, // Helper->self, 8.0s cast, range 60 width 60 rect
    ParalyzingSpikes = 50532, // 4C95->self, 3.0s cast, single-target
    Dreadwash = 48485, // SahaginPiece->self, 8.0s cast, range 30 circle

    // Ymir
    AutoAttackHeadSnatch = 48477, // YmirPiece->self, no cast, range 7 ?-degree cone
    YmirTeleport = 48476, // YmirPiece->location, no cast, single-target
    BlanketThunder = 48479, // YmirPiece->self, 5.0s cast, range 40 circle
}

public enum SID : uint
{
    VulnerabilityDown = 2198,
    ParalyzingSpikes = 5434, // none->4C95, extra=0x64
}

public enum TetherID : uint
{
    ParalyzingSpikesTether = 6, // 4C95->YmirPiece
}

sealed class WaterII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WaterII, 6.0f);
sealed class BlanketThunder(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.BlanketThunder);
// Tsunami's push also hits everyone: announced as well.
sealed class TsunamiRaidwide(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.Tsunami);
sealed class Dreadwash(ModuleBase module) : Components.CastInterruptHint(module, (uint)AID.Dreadwash);

// Head Snatch, Ymir's auto-attack, hits everyone in a cone along her facing (she turns slowly), not one target:
// measured 11y and 60 degrees, drawn a little wide. Stands down while a timed mechanic is pending.
sealed class HeadSnatch(ModuleBase module) : Components.Cleave(module, (uint)AID.AutoAttackHeadSnatch, new AOEShapeCone(11.0f, 70.0f.Degrees()))
{
    protected override bool AvoidOwnPet => true;

    public override List<(Actor origin, Actor target, Angle angle)> OriginsAndTargets()
    {
        var list = base.OriginsAndTargets();
        for (var i = 0; i < list.Count; ++i)
        {
            list[i] = (list[i].origin, list[i].target, list[i].origin.Rotation);
        }

        return list;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (TimedMechanicPending(hints))
        {
            return;
        }

        foreach (var (origin, target, angle) in OriginsAndTargets())
        {
            if (actor != target)
            {
                hints.AddForbiddenZone(Shape, origin.Position, angle, World.FutureTime(1.5d));
            }
            else
            {
                AddTargetSpecificHints(actor, origin, hints, World.FutureTime(1.5d));
            }
        }
    }
}

sealed class ParalyzingSpikes(ModuleBase module) : Components.GenericInvincible(module, "Attacking boss with spikes debuff!")
{
    private readonly List<Actor> avoidBosses = [];

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.ParalyzingSpikes && !avoidBosses.Contains(caster))
        {
            avoidBosses.Add(caster);
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ParalyzingSpikes)
        {
            avoidBosses.Remove(actor);
        }
    }

    protected override ReadOnlySpan<Actor> ForbiddenTargets(int slot, Actor actor) => CollectionsMarshal.AsSpan(avoidBosses);
}

// Ymir takes almost no damage while her shell lives: forbidden meanwhile, so the rotation breaks the shell.
sealed class VulnDown(ModuleBase module) : Components.GenericInvincible(module)
{
    private readonly List<Actor> avoidBosses = [];

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.VulnerabilityDown && !avoidBosses.Contains(actor))
        {
            avoidBosses.Add(actor);
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.VulnerabilityDown)
        {
            avoidBosses.Remove(actor);
        }
    }

    protected override ReadOnlySpan<Actor> ForbiddenTargets(int slot, Actor actor) => CollectionsMarshal.AsSpan(avoidBosses);
}

// The push lands about 0.5s after the cast, from where the player then stands, so the zone is held a second longer.
// Tested a yalm inside the walls: the dodge's margin cannot keep off the edge of a yes-or-no test.
sealed class Tsunami(ModuleBase module) : Components.SimpleKnockbacks(module, (uint)AID.Tsunami, 35.0f, kind: Kind.DirForward)
{
    private const float HalfSize = 19.0f;
    private WDir lastPush;
    private DateTime holdUntil;

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            lastPush = Distance * spell.Rotation.ToDirection();
            holdUntil = World.FutureTime(1d);
        }
        base.OnCastFinished(caster, spell);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Casters.Count > 0)
        {
            var knockback = Casters[0];
            if (!IsImmune(slot, knockback.Activation))
            {
                hints.AddForbiddenZone(new SDKnockbackInAABBRectFixedDirection(Module.Center, Distance * knockback.Direction.ToDirection(), HalfSize, HalfSize),
                    knockback.Activation);
            }
        }
        else if (World.CurrentTime < holdUntil && !IsImmune(slot, holdUntil))
        {
            hints.AddForbiddenZone(new SDKnockbackInAABBRectFixedDirection(Module.Center, lastPush, HalfSize, HalfSize), World.CurrentTime);
        }
    }
}

// Stopped by a stun (Buffalo's War Cry).
sealed class BlanketThunderStun(ModuleBase module) : Components.CastInterruptHint(module, (uint)AID.BlanketThunder, canBeInterrupted: false, canBeStunned: true, showNameInHint: true);

sealed class YmirPieceStates : StateMachineBuilder
{
    public YmirPieceStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BlanketThunderStun>()
            .ActivateOnEnter<WaterII>()
            .ActivateOnEnter<Tsunami>()
            .ActivateOnEnter<TsunamiRaidwide>()
            .ActivateOnEnter<BlanketThunder>()
            .ActivateOnEnter<ParalyzingSpikes>()
            .ActivateOnEnter<VulnDown>()
            .ActivateOnEnter<Dreadwash>()
            .ActivateOnEnter<HeadSnatch>()
            .Raw.Update = () => AllDeadOrDestroyed(YmirPiece.Bosses);
    }
}

[ModuleInfo(CFCID = 1090u, NameID = 14569u, PrimaryActorOID = (uint)OID.YmirPiece, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Equilius (ported from BMR)")]
public sealed class YmirPiece(WorldState ws, Actor primary) : ModuleBase(ws, primary, new(120f, 0f), new ArenaBoundsSquare(20f))
{
    public static readonly uint[] Bosses = [(uint)OID.YmirPiece, (uint)OID.SahaginPiece];

    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        // Runs after the components, so it must not overwrite their forbids.
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            if (e.Priority <= AIHints.Enemy.PriorityInvincible)
            {
                continue;
            }
            e.Priority = e.Actor.OID switch
            {
                (uint)OID.YmirShell => 3,
                (uint)OID.YmirPiece => 2,
                (uint)OID.SahaginPiece => e.Actor.FindStatus((uint)SID.ParalyzingSpikes) != null ? AIHints.Enemy.PriorityForbidden : 1,
                _ => 0
            };
        }
    }

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actors(this, Bosses);
    }

    private readonly string[] _prePullHints = [
        "This fight is easy, break shell, kill the snail then kill the 2nd boss.",
        "Interrupt the Dreadwash spell or use your pet to take the damage down."
    ];

    public override string[] PrePullHints => _prePullHints;
}
