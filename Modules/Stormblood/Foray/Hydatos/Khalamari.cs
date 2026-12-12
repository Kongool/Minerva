// Eureka Hydatos, Khalamari (NM, R4.0). Written from the last 42s of one pull, 2026-12-12 16:36; BossmodReborn has
// only its name.
//  - Flawless Bubbles come up three at a time every five seconds, 15y to 45y out, and drift in at 0.7 to 1.6y a second
//    until one is a yalm or three from a player. Then Riptide (1.0s, 5y round the bubble): everyone in it is held
//    (status 149, 3.4s to 4.5s) and some are drawn onto the bubble, where Watery Grave (2y, 1.1s later) shuts them in
//    it (status 1768, 8.0s on Saar). Neither does damage; they cost the time. In these 40s: Saar 9s, Grakur two holds,
//    Korha one. A second is too short a cast to walk out of, so every bubble that has not gone off yet is ground to
//    keep 6.5y from, all the time; a bubble does it once.
//  - Mantle Drill: a charge to where a player stood, 3 wide on the sheet; it hit Grakur (5,712) at 1.9y off its line,
//    so drawn 5 wide.
//  - Waterga III: the sheet's circle of 8 at a spot.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
using System.Collections.Generic;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Khalamari;

public enum OID : uint
{
    Boss = 0x2688, // R4.0
    Paralarva = 0x26F0, // R2.0
    FlawlessBubble = 0x26F1 // R1.0
}

public enum AID : uint
{
    AutoAttack = 14858, // Boss->player, no cast, single-target
    MantleDrill = 14860, // Boss->player's spot, 3.0s cast, charge
    WatergaIII = 14861, // Boss->location, 3.0s cast, range 8 circle
    AutoAttackParalarva = 14862, // Paralarva->player, no cast, single-target
    BubbleHolds = 14864, // FlawlessBubble->player, no cast, on the one shut in it
    Riptide = 14865, // FlawlessBubble->self, 1.0s cast, range 5 circle
    WateryGrave = 14866 // FlawlessBubble->self, no cast, range 2 circle, 1.1s after Riptide
}

sealed class MantleDrill(ModuleBase module) : Components.ChargeAOEs(module, (uint)AID.MantleDrill, 2.5f);
sealed class WatergaIII(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WatergaIII, 8f);

sealed class FlawlessBubbles(ModuleBase module) : Components.Voidzone(module, 6.5f, m => ((Khalamari)m).LiveBubbles())
{
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.WateryGrave)
            ((Khalamari)Module).Spent.Add(caster.InstanceID);
    }
}

sealed class KhalamariStates : StateMachineBuilder
{
    public KhalamariStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<MantleDrill>()
            .ActivateOnEnter<WatergaIII>()
            .ActivateOnEnter<FlawlessBubbles>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8063u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Khalamari(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    /// <summary>Bubbles that have gone off: Riptide and its Watery Grave are done, and it does not do them again.</summary>
    public readonly HashSet<ulong> Spent = [];

    public IEnumerable<Actor> LiveBubbles()
    {
        foreach (var b in Enemies((uint)OID.FlawlessBubble))
            if (!Spent.Contains(b.InstanceID))
                yield return b;
    }

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Paralarva));
        Arena.Actors(Enemies((uint)OID.FlawlessBubble));
    }
}
