// Eureka Hydatos, Piasa (NM, R3.36). Written from one pull of 86s, 2026-12-12 16:55; BossmodReborn has only its name.
//  - Molt drops three Plumes Portentious. Piasa then cuts them one at a time: Feathercut (15335, 2.5s; it hops a few
//    yalms first and the line starts where it lands) is aimed along a plume, and that plume bursts 1.1s to 1.7s after
//    the cut lands: Thermal Tumult, 20y round the plume, no cast bar, no damage, and status 1510 for 15.0s -- the
//    toon cannot move or act, and the status ends when something hits it.
//  - What hits it is Wingbeat (3.0s, a cone 12y from Piasa's middle, 60 degrees by its omen), which Piasa turns on
//    the sleepers: 35,365 and 37,414 on two toons with 34,300 HP, both dead from full; Korha 12,154. A toon at 12.3y
//    was missed.
//  - So the burst is the thing to be out of. A Feathercut with a plume on its line draws 20.5y round that plume, due
//    3.5s after the cast starts (the soonest seen), until the plume has burst.
//  - Wind Unbound: 40y past its edge, everyone (10,000 to 12,000 on ours).
//  - Not seen, from the sheet: Eye of the Fierce (15272, 40y, no omen), taken for a gaze by its name.
// Whatever else it does is left to the cast-bar guess (EurekaNM).
using System;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Piasa;

public enum OID : uint
{
    Boss = 0x2762, // R3.36
    PlumePortentious = 0x2764, // R0.5
    VividGastornis = 0x26B3 // R0.9
}

public enum AID : uint
{
    AutoAttack = 15494, // Boss->player, no cast, single-target
    Feathercut = 15269, // Boss->self, 2.5s cast, range 10 width 4 rect
    FeathercutPlume = 15335, // Boss->self at a spot, 2.5s cast, range 10 width 4 rect from where it lands, along a plume
    Wingbeat = 15271, // Boss->self at a spot, 3.0s cast, range 12 60-degree cone
    EyeOfTheFierce = 15272, // not seen; the sheet's 40+R circle with no omen
    WindUnbound = 15273, // Boss->self, 3.0s cast, range 40+R circle
    ThermalTumult = 15274, // PlumePortentious->self, no cast, range 20 circle, status 1510 for 15s
    Molt = 15334, // Boss->self, 3.0s cast; the plumes come up 2s later
    AutoAttackGastornis = 15216, // VividGastornis->player, no cast, single-target
    Peck = 15298 // VividGastornis->player, no cast, single-target
}

sealed class Feathercut(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.Feathercut, (uint)AID.FeathercutPlume], new AOEShapeRect(10f, 2f));
sealed class Wingbeat(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Wingbeat, new AOEShapeCone(12f, 30f.Degrees()));
sealed class WindUnbound(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.WindUnbound);
sealed class EyeOfTheFierce(ModuleBase module) : Components.CastGaze(module, (uint)AID.EyeOfTheFierce);

sealed class ThermalTumult(ModuleBase module) : Components.GenericAOEs(module, (uint)AID.ThermalTumult)
{
    private const double CutToBurst = 3.5d; // from the Feathercut's cast start; 3.5s, 4.1s and 4.2s seen
    private const double GivenUp = 8d;

    private static readonly AOEShapeCircle Shape = new(20.5f);
    private readonly AOEInstance[] aoe = new AOEInstance[1];
    private Actor? plume;
    private DateTime burst;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (plume == null)
            return [];
        if (plume.IsDeadOrDestroyed || (World.CurrentTime - burst).TotalSeconds > GivenUp - CutToBurst)
        {
            plume = null;
            return [];
        }
        aoe[0] = new(Shape, plume.Position, default, burst);
        return aoe;
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID is not ((uint)AID.Feathercut or (uint)AID.FeathercutPlume))
            return;
        // the plume this cut is aimed along: on its line, nearest the line
        var from = spell.LocXZ != default ? spell.LocXZ : caster.Position;
        var dir = spell.Rotation.ToDirection();
        Actor? best = null;
        var bestOff = 4f;
        foreach (var p in Module.Enemies((uint)OID.PlumePortentious))
        {
            if (p.IsDeadOrDestroyed)
                continue;
            var to = p.Position - from;
            var along = to.Dot(dir);
            var off = MathF.Abs(to.Dot(dir.OrthoL()));
            if (along is > -1f and < 13f && off < bestOff)
            {
                best = p;
                bestOff = off;
            }
        }
        if (best != null)
        {
            plume = best;
            burst = World.FutureTime(CutToBurst);
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.ThermalTumult && caster == plume)
            plume = null;
    }
}

sealed class PiasaStates : StateMachineBuilder
{
    public PiasaStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Feathercut>()
            .ActivateOnEnter<Wingbeat>()
            .ActivateOnEnter<WindUnbound>()
            .ActivateOnEnter<EyeOfTheFierce>()
            .ActivateOnEnter<ThermalTumult>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 8073u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Piasa(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.PlumePortentious));
        Arena.Actors(Enemies((uint)OID.VividGastornis));
    }
}
