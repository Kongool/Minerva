// Eureka Hydatos, King Goldemar (NM). Hand-written from one pull; BossmodReborn has only its name.
// Hellclap has no omen and its centre is unknown, so it is drawn round both Goldemar and its target.
// Not covered: Dead or Undead, Hellsnap, Necromancy (left to the cast-bar guess).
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

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        var boss = Module.PrimaryActor;
        if (boss.CastInfo is not { } cast || cast.Action.ID != (uint)AID.Hellclap)
            return [];

        var activation = Module.CastFinishAt(cast);
        aoes[0] = new(Shape, boss.Position, default, activation);
        if (cast.TargetID == actor.InstanceID || World.Actors.Find(cast.TargetID) is not { IsDead: false } target)
            return aoes.AsSpan(0, 1);
        aoes[1] = new(Shape, target.Position, default, activation);
        return aoes;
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
