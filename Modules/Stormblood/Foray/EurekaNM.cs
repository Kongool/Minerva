// Eureka notorious monsters: what their boss modules share.
// A module is in charge only once its monster has been pulled (ModuleBase.OpenField), so the boss is the one to be on.
// The cast-bar guess goes on drawing every cast a module's AID enum does not name: the zone's own mobs, and whatever
// the monster did in no recording.
using System;
using Minerva;

namespace Minerva.Stormblood.Foray;

public abstract class EurekaNM(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
{
    protected override bool GuessCoversOthers => true;

    /// <summary>An enemy of this fight that is not worth attacking.</summary>
    protected virtual bool Pointless(uint oid) => false;

    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        // everything else keeps what it was seeded with: in combat 0, idle undesirable
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            if (e.Actor == PrimaryActor)
            {
                // a component's forbid stands (Barong's Blaze Spikes)
                if (e.Priority > AIHints.Enemy.PriorityInvincible)
                    e.Priority = 1;
            }
            else if (Pointless(e.Actor.OID))
            {
                e.Priority = AIHints.Enemy.PriorityPointless;
            }
        }
    }
}

/// <summary>
/// A cleave in front of the monster with no cast bar: its front is forbidden to all but its target. Drawn along both
/// its facing and the line to its target, since it fires while turning. <paramref name="rest"/> is how long after one
/// it is known not to come again; 0 if only one was seen.
/// </summary>
public abstract class UncastCleave(ModuleBase module, uint aid, AOEShape shape, double rest) : ModuleComponent(module)
{
    private DateTime last;

    public override void OnEventCast(Actor caster, ActorCastEvent cast)
    {
        if (cast.Action.ID == aid)
            this.last = World.CurrentTime;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var boss = Module.PrimaryActor;
        if (boss.IsDeadOrDestroyed || !boss.InCombat || boss.TargetID == actor.InstanceID || (World.CurrentTime - this.last).TotalSeconds < rest)
            return;
        // the cone never clears, so a toon coming at the monster from in front walks round it instead of waiting
        hints.WalkBackAroundLiveGround = true;
        hints.AddForbiddenZone(shape, boss.Position, boss.Rotation);
        if (World.Actors.Find(boss.TargetID) is { IsDeadOrDestroyed: false } target && (target.Position - boss.Position).LengthSq() > 0.01f)
            hints.AddForbiddenZone(shape, boss.Position, Angle.FromDirection(target.Position - boss.Position));
    }
}
