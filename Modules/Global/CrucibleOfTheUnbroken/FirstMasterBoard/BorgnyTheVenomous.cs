// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Global.CrucibleOfTheUnbroken.FirstMasterBoard.BorgnyTheVenomous;

public enum OID : uint {
    BorgnyTheVenomous = 0x4CD8,
    Helper = 0x233C,
    MagitekArmorPuddle = 0x1EB704, // R0.500, x0 (spawn during fight), EventObj type
    PoisonCloud = 0x4CDA, // R2.000, x0 (spawn during fight)
    ToxicMass = 0x4CD9, // R1.200, x0 (spawn during fight)
}

public enum AID : uint {
    AutoAttack = 49680, // BorgnyTheVenomous->player, no cast, single-target
    Teleport = 48806, // BorgnyTheVenomous->location, no cast, single-target
    ToxicBreathBoss = 48807, // BorgnyTheVenomous->self, 3.0s cast, single-target
    ToxicBreath = 48808, // Helper->self, no cast, range ?-60 donut
    ToxicVomitBoss = 48809, // BorgnyTheVenomous->player, 3.5+1.5s cast, range 6 circle
    ToxicVomit = 48810, // BorgnyTheVenomous->player, no cast, range 6 circle
    CauterizeBoss = 48813, // BorgnyTheVenomous->self, 5.2+0.8s cast, single-target
    Cauterize = 48814, // Helper->self, 6.0s cast, range 48 width 20 rect
    TouchdownBoss = 48815, // BorgnyTheVenomous->self, 4.0s cast, single-target
    TouchdownKnockback = 48816, // Helper->self, 4.0s cast, range ?-60 donut
    TouchdownAOE = 48828, // Helper->self, 5.5s cast, range 6 circle
    FumingVomitBoss = 48811, // BorgnyTheVenomous->self, 4.0+2.0s cast, single-target
    FumingVomit = 48812, // Helper->location, 6.0s cast, range 6 circle
    WrigglingPhlegmBoss = 48817, // BorgnyTheVenomous->self, 7.9s cast, single-target
    WrigglingPhlegmTeleport = 48818, // BorgnyTheVenomous->location, no cast, single-target
    WrigglingPhlegm = 48819, // Helper->location, 4.0s cast, range 6 circle
    NoxiousExplosion = 48821, // ToxicMass->self, no cast, range 60 circle
}

public enum SID : uint {
    Toxicosis = 5183, // BorgnyTheVenomous->player, extra=0x1/0x2
}

public enum IconID : uint {
    ToxicVomitIcon = 171, // player->self
    WrigglingPhlegmLockOn = 669, // player->self
}

public enum TetherID : uint {
    ToxicVomitTether = 17, // BorgnyTheVenomous->player
}

sealed class Cauterize(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Cauterize, new AOEShapeRect(40.0f, 10.0f));
sealed class TouchdownKnockback(ModuleBase module) : Components.SimpleKnockbacks(module, (uint)AID.TouchdownKnockback, 30.0f, stopAtWall: true);
sealed class TouchdownAOE(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.TouchdownAOE, 6.0f);
sealed class FumingVomit(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.FumingVomit, 6.0f);

sealed class ToxicBreathBoss(ModuleBase module) : Components.GenericAOEs(module) {
    private readonly List<AOEInstance> aoes = [];
    private readonly AOEShapeCone shape = new(60.0f, 60.0f.Degrees());

    // The breath's first hit lands about 2.7s after the cast bar ends, then five more a second apart. Timed 2.4s
    // after the bar: timed to its end, the dodge cuts through the Poison Clouds to leave the cone.
    public override void OnCastStarted(Actor caster, ActorCastInfo spell) {
        if (spell.Action.ID == (uint)AID.ToxicBreathBoss) {
            var origin = Module.Center - Module.Bounds.Radius * spell.Rotation.ToDirection();
            aoes.Add(new(shape, origin, spell.Rotation, Module.CastFinishAt(spell, 2.4d)));
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell) {
        if (spell.Action.ID == (uint)AID.ToxicBreath) {
            NumCasts++;

            if (NumCasts == 6) {
                aoes.Clear();
                NumCasts = 0;
            }
        }
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(aoes);
}

sealed class ToxicVomit(ModuleBase module) : Components.BaitAwayIcon(module, 6.0f, (uint)IconID.ToxicVomitIcon) {
    public override void OnEventCast(Actor caster, ActorCastEvent spell) {
        if (spell.Action.ID is (uint)AID.ToxicVomitBoss or (uint)AID.ToxicVomit) {
            NumCasts++;

            if (NumCasts == 4) {
                CurrentBaits.Clear();
                NumCasts = 0;
            }
        }
    }
}

sealed class MagitekArmorPuddles(ModuleBase module) : Components.Voidzone(module, 6.0f, GetVoidzones) {
    private static Actor[] GetVoidzones(ModuleBase module) {
        var enemies = module.Enemies((uint)OID.MagitekArmorPuddle);
        var count = enemies.Count;
        if (count == 0)
            return [];

        var voidzones = new Actor[count];
        var index = 0;
        for (var i = 0; i < count; ++i) {
            var z = enemies[i];
            if (z.EventState != 7)
                voidzones[index++] = z;
        }
        return voidzones[..index];
    }
}

// The clouds drift straight at about 2y/s, opposite the way they faced on spawning. The next 8y of each path costs
// the dodge extra walking, so it steps off the path, not along it. A cost, not a forbidden zone: twenty forbidden
// lanes boxed in the escape from Toxic Breath.
sealed class PoisonClouds(ModuleBase module) : Components.GenericAOEs(module) {
    private const float Speed = 2.0f;
    private const int SecondsAhead = 4;
    private const float LanePenalty = 4.0f;  // goal score: 2 yalms of walking each
    private readonly List<AOEInstance> aoes = [];
    private readonly List<(WPos origin, Angle heading)> lanes = [];
    private readonly List<(Actor actor, WDir travel)> puddles = [];
    private readonly AOEShapeCapsule shape = new(2.0f, 2.5f);
    private readonly AOEShapeCapsule laneShape = new(2.0f, Speed * SecondsAhead);

    public override void OnActorCreated(Actor actor) {
        if (actor.OID is (uint)OID.PoisonCloud) {
            puddles.Add((actor, -actor.Rotation.ToDirection()));
        }
    }

    public override void OnActorDestroyed(Actor actor) {
        if (actor.OID is (uint)OID.PoisonCloud) {
            puddles.RemoveAll(p => p.actor == actor);
        }
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(aoes);

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) {
        base.AddAIHints(slot, actor, assignment, hints);
        if (lanes.Count == 0) {
            return;
        }
        var ahead = lanes.ToArray();
        hints.GoalZones.Add(p => {
            foreach (var (origin, heading) in ahead) {
                if (laneShape.Check(p, origin, heading)) {
                    return -LanePenalty;
                }
            }
            return 0f;
        });
    }

    public override void Update() {
        aoes.Clear();
        lanes.Clear();
        foreach (var (puddle, travel) in puddles) {
            aoes.Add(new(shape, puddle.Position, puddle.Rotation, color: Colors.Danger));
            lanes.Add((puddle.Position, Angle.FromDirection(travel)));
        }
    }
}

sealed class WrigglingPhlegm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WrigglingPhlegm, 6.0f);
sealed class WrigglingPhlegmBait(ModuleBase module) : Components.BaitAwayIcon(module, 6.0f, (uint)IconID.WrigglingPhlegmLockOn) {

    public override void OnEventCast(Actor caster, ActorCastEvent spell) {}

    public override void OnCastStarted(Actor caster, ActorCastInfo spell) {
        base.OnCastStarted(caster, spell);
        if (spell.Action.ID == (uint)AID.WrigglingPhlegm) {
            if (CurrentBaits.Count > 0) {
                CurrentBaits.RemoveAt(0);
            }
        }
    }

    public override void AddHints(int slot, Actor actor, TextHints hints) {
        base.AddHints(slot, actor, hints);

        if (CurrentBaits.Count == 0) {
            return;
        }

        hints.Add("Bait away from puddles!");
    }
}

sealed class BorgnyTheVenomousStates : StateMachineBuilder {
    public BorgnyTheVenomousStates(ModuleBase module) : base(module) {
        TrivialPhase()
            .ActivateOnEnter<ToxicBreathBoss>()
            .ActivateOnEnter<ToxicVomit>()
            .ActivateOnEnter<MagitekArmorPuddles>()
            .ActivateOnEnter<TouchdownKnockback>()
            .ActivateOnEnter<TouchdownAOE>()
            .ActivateOnEnter<FumingVomit>()
            .ActivateOnEnter<Cauterize>()
            .ActivateOnEnter<PoisonClouds>()
            .ActivateOnEnter<WrigglingPhlegmBait>()
            .ActivateOnEnter<WrigglingPhlegm>();
    }
}

[ModuleInfo(CFCID = 1091u, NameID = 14628u, PrimaryActorOID = (uint)OID.BorgnyTheVenomous, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Equilius (ported from BMR)")]
public sealed class BorgnyTheVenomous(WorldState ws, Actor primary) : ModuleBase(ws, primary, new(920f, -420f), new ArenaBoundsCircle(20f)) {
    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) {
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i) {
            var e = hints.PotentialTargets[i];
            e.Priority = e.Actor.OID switch {
                (uint)OID.ToxicMass => 2,
                (uint)OID.BorgnyTheVenomous => 1,
                _ => 0
            };
        }
    }

    protected override void DrawEnemies(int pcSlot, Actor pc) {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.ToxicMass));
    }
}
