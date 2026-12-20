// Eureka Hydatos, King Goldemar (NM, R2.6). Written from the last 28s of one pull, 2026-12-20 15:32; BossmodReborn has
// only its name. Players outside the party are not in the recording as actors, so what hit them cannot be placed.
//  - Hellclap (14934, 4.0s, cast on the player it is attacking): 5y on the sheet, no omen. Hit 13: ours at 1.2y, 3.4y
//    and 4.1y from Goldemar (9,100 on the melee, 2,269 on Korha), and missed one at 7.3y. The player it was cast on
//    stood 5.9y from Goldemar when the cast began and is not in the recording, so one pull cannot say whether the
//    circle lies round Goldemar or round that player. Both are drawn, the second following the player as Fire Toss
//    does. The one round Goldemar costs a melee toon nothing: its reach is 5.6y from Goldemar's middle.
//  - Dunur Strike (14929, 4.0s, on itself): two more "King Goldemar" (0x276F, R0.5) appear 0.3s into it and cast
//    Dunur Strike (14932, 4.0s): 8y round each, by the sheet and its omen. Goldemar died before they landed.
//  - Not seen, from the sheet: Thundris Shriek (14930, 50y, everyone).
// Whatever else it does (Dead or Undead 14935-14937, Hellsnap 14933, Necromancy 14931) is left to the cast-bar guess
// (EurekaNM).
using System;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.KingGoldemar;

public enum OID : uint
{
    Boss = 0x2745, // R2.6
    DunurStrikeSource = 0x276F // R0.5, named King Goldemar
}

public enum AID : uint
{
    AutoAttack = 14928, // Boss->player, no cast, single-target
    DunurStrikeVisual = 14929, // Boss->self, 4.0s cast, single-target
    ThundrisShriek = 14930, // Boss->self, range 50 circle (not seen)
    DunurStrike = 14932, // DunurStrikeSource->self, 4.0s cast, range 8 circle
    Hellclap = 14934 // Boss->player, 4.0s cast, range 5 circle
}

sealed class DunurStrike(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DunurStrike, 8f);
sealed class ThundrisShriek(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.ThundrisShriek);

sealed class Hellclap(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.Hellclap)
{
    private static readonly AOEShapeCircle Shape = new(5f);
    private readonly AOEInstance[] aoes = new AOEInstance[2];
    private ulong target;
    private DateTime activation;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (activation == default)
            return [];
        if ((World.CurrentTime - activation).TotalSeconds > 1d)
        {
            activation = default; // Goldemar died casting it
            return [];
        }

        var n = 0;
        aoes[n++] = new(Shape, Module.PrimaryActor.Position, default, activation);
        if (target != actor.InstanceID && World.Actors.Find(target) is { IsDead: false } t)
            aoes[n++] = new(Shape, t.Position, default, activation);
        return aoes.AsSpan(0, n);
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Hellclap)
        {
            target = spell.TargetID;
            activation = Module.CastFinishAt(spell);
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Hellclap)
            activation = default;
    }
}

sealed class KingGoldemarStates : StateMachineBuilder
{
    public KingGoldemarStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Hellclap>()
            .ActivateOnEnter<DunurStrike>()
            .ActivateOnEnter<ThundrisShriek>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 7966u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class KingGoldemar(WorldState ws, Actor primary) : EurekaNM(ws, primary);
