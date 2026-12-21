// Lost City of Amdapor, Decaying Gourmand. Hand-written from short kills; BossmodReborn has no module for this dungeon.
// Attractant marks a player as Prey, who is Inhaled and then Devoured until the Voracious Maw on the boss is killed.
// Prey passes to any party member the marked player comes near.
// Not covered: avoiding being eaten, the puddle Moldy Phlegm leaves (effect unknown), Dirty Sneeze.
using Minerva;

namespace Minerva.RealmReborn.Dungeon.D20LostCityOfAmdapor.D201DecayingGourmand;

public enum OID : uint
{
    DecayingGourmand = 0xA80, // R2.85
    VoraciousMaw = 0xA81, // R2.85, 2,873 HP, on top of the boss while someone is inside it
    MoldyPhlegm = 0x1E8FC7 // R0.5 event object, where Moldy Phlegm landed
}

public enum AID : uint
{
    AutoAttack = 870, // Decaying Gourmand->tank, no cast, single-target
    MoldyPhlegm = 941, // Decaying Gourmand->location, 2.2s cast, range 6 circle
    Attractant = 1845, // Decaying Gourmand->player, no cast: Prey
    Devour = 1846, // Decaying Gourmand->the prey, no cast
    DirtySneeze = 1847, // Decaying Gourmand->player, no cast, single-target
    SporeCloud = 1849, // Decaying Gourmand->self, no cast, everyone not devoured: Poison
    Spit = 1850, // Decaying Gourmand->self, no cast, when the Maw dies: whoever was inside is out
    Inhale = 1854 // Decaying Gourmand->the prey, no cast: Stun
}

public enum SID : uint
{
    Prey = 420,
    Devoured = 421,
    SlipperyPrey = 475
}

sealed class MoldyPhlegm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MoldyPhlegm, 6f);

sealed class VoraciousMaw(ModuleBase module) : ModuleComponent(module)
{
    public override void AddGlobalHints(GlobalHints hints)
    {
        var maws = Module.Enemies((uint)OID.VoraciousMaw);
        for (var i = 0; i < maws.Count; ++i)
        {
            if (!maws[i].IsDeadOrDestroyed)
            {
                hints.Add("Kill the Voracious Maw!");
                return;
            }
        }
    }
}

sealed class D201DecayingGourmandStates : StateMachineBuilder
{
    public D201DecayingGourmandStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<MoldyPhlegm>()
            .ActivateOnEnter<VoraciousMaw>();
    }
}

[ModuleInfo(Group = ModuleGroup.CFC, GroupID = 22u, CFCID = 22u, NameID = 2556u, PrimaryActorOID = (uint)OID.DecayingGourmand, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva (from recordings)")]
// the room is a guess from the door at (98, 0) and where the party walked; the walls are unknown
public sealed class D201DecayingGourmand(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(98f, -28f), new ArenaBoundsRect(17f, 28f))
{
    // Whoever is inside the Maw is helpless until it dies, and a rotation left to itself stays on the boss.
    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            e.Priority = e.Actor.OID switch
            {
                (uint)OID.VoraciousMaw => 2,
                (uint)OID.DecayingGourmand => 1,
                _ => 0
            };
        }
    }

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.VoraciousMaw));
    }
}
