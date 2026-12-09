// Eureka Pyros NMs: what their boss modules share.
// The toons do not go in on their own here (the user, 2026-12-08: "on these modules we dont run in right away"). A boss
// module loads as soon as its boss exists, and one that ranks its boss has every toon within 30y walked to it and
// attacking, which starts an NM nobody has started. So these keep the rule the field had before they existed: the boss
// is one to fight once this toon has it targeted, or once it has turned on one of the party, and from then on for the
// rest of the fight. Until then the toon only dodges.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros;

public abstract class PyrosNM(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
{
    private BitMask joined;

    // Nor is a toon walked onto the floor because somebody else pulled: off it, this fight is not theirs, and they
    // keep the field's cast-bar guesses and their own targets until they have stood within 30y of the pulled boss.
    protected override bool OnlyForThoseOnItsFloor => true;

    /// <summary>An enemy of this fight that is not worth attacking.</summary>
    protected virtual bool Pointless(uint oid) => false;

    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var mine = actor.TargetID == PrimaryActor.InstanceID || PrimaryActor.InCombat && World.Party.FindSlot(PrimaryActor.TargetID) >= 0;
        if (slot >= 0)
        {
            joined[slot] |= mine;
            mine = joined[slot];
        }
        if (!mine)
        {
            hints.UptimeHeld = true;
        }

        // everything else keeps what it was seeded with: in combat 0, idle undesirable
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            if (e.Actor == PrimaryActor)
            {
                e.Priority = mine ? 1 : AIHints.Enemy.PriorityUndesirable;
            }
            else if (Pointless(e.Actor.OID))
            {
                e.Priority = AIHints.Enemy.PriorityPointless;
            }
        }
    }
}
