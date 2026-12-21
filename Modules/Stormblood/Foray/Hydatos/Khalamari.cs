// Eureka Hydatos, Khalamari (NM). Hand-written from one pull; BossmodReborn has only its name.
// Flawless Bubbles drift at players, then hold and shut in whoever is near (Riptide, a 1.0s cast, then Watery Grave).
// The cast is too short to walk out of, so every bubble that has not gone off is kept 6.5y from.
// Mantle Drill is 3 wide on the sheet; it hit 1.9y off its line and is drawn 5 wide.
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
    /// <summary>Bubbles that have gone off; a bubble does it once.</summary>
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
