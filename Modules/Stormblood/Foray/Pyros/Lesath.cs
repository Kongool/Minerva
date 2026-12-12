// Eureka Pyros, Lesath (NM, R3.6). Written from the pull of 2026-12-08 18:48 (54s, recorded from four clients);
// BossmodReborn has no Pyros fights. Shapes are the game's sheet held against where the recorded toons stood.
//  - Magma (8.7s, six circles of 8 laid round Lesath after its instant Borehole) and Flying Press (1.7s, a push of
//    18y from Lesath for everyone, which resolves 1.7s before Magma): Saar and Grakur stood clear of every circle for
//    the whole cast and were thrown into one. The push starts 1.13-1.15s after the cast (all four toons) and is 16.6y
//    along when Magma goes off, so there is no walking out: the start has to be one whose landing is clear.
//  - Molten Silk: two 270-degree cones (toons 6-8y out in the quarter opposite the cast's rotation were missed by
//    both) and a ring (a toon 0.5y from the centre was missed; nobody stood in the ring, so its hole is the sheet's
//    guess of 2 and its reach is taken from Lesath's edge).
//  - Not seen: Exaflare (13880). Bird Eaters are the trash it stands among; their two casts are here because the
//    cast-bar guess stands down while a boss module runs.
using System;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Pyros.Lesath;

public enum OID : uint
{
    Boss = 0x2483, // R3.6
    Helper = 0x25A0, // R0.5, casts Magma
    BirdEater = 0x24F4 // R2.4, field trash
}

public enum AID : uint
{
    AutoAttack = 13481, // Boss->player, no cast, single-target

    FlyingPress = 13875, // Boss->self, 1.7s cast, range 50 circle, knockback 18 away from the boss 1.15s later
    MoltenSilkRing = 13876, // Boss->self, 2.5s cast, ring
    MoltenSilk1 = 13877, // Boss->self, 2.5s cast, range 8+R 270-degree cone
    MoltenSilk2 = 13878, // Boss->self, 2.5s cast, range 8+R 270-degree cone
    Borehole = 13879, // Boss->self, no cast, single-target; the Magma helpers appear 1.1s later
    Magma = 13881, // Helper->location, 8.7s cast, range 8 circle
    FlyingPressJump = 13951, // Boss->self, 0.6s cast, single-target; Lesath lands 10y off

    Silkscreen = 14035, // BirdEater->self, 2.7s cast, range 15+R width 4 rect
    DeadlyThrust = 13912 // BirdEater->self, 2.7s cast, range 10+R 90-degree cone
}

sealed class MoltenSilk(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.MoltenSilk1, (uint)AID.MoltenSilk2], new AOEShapeCone(11.6f, 135f.Degrees()));
sealed class MoltenSilkRing(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.MoltenSilkRing, new AOEShapeDonut(2f, 13.6f));
sealed class Magma(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Magma, 8f);
sealed class Silkscreen(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Silkscreen, new AOEShapeRect(17.4f, 2f));
sealed class DeadlyThrust(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.DeadlyThrust, new AOEShapeCone(12.4f, 45f.Degrees()));

sealed class FlyingPress(ModuleBase module) : Components.GenericKnockback(module)
{
    private const float PushDistance = 18f;

    // the push starts 1.13-1.15s after the cast ends, from wherever the toon stands by then: the guard stays until it has
    private const double PushStartsAfter = 1.2d;

    private Knockback[] push = [];
    private DateTime heldUntil;
    private Magma? magma;

    public override ReadOnlySpan<Knockback> ActiveKnockbacks(int slot, Actor actor) => push;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.FlyingPress)
        {
            push = [new(caster.Position, PushDistance, Module.CastFinishAt(spell))];
            heldUntil = default;
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.FlyingPress)
        {
            heldUntil = World.FutureTime(PushStartsAfter);
        }
    }

    public override void Update()
    {
        base.Update();
        if (heldUntil != default && World.CurrentTime >= heldUntil)
        {
            push = [];
            heldUntil = default;
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (push.Length == 0 || IsImmune(slot, push[0].Activation))
        {
            return;
        }
        magma ??= Module.FindComponent<Magma>();
        if (magma == null || magma.Casters.Count == 0)
        {
            return;
        }
        var circles = new WPos[magma.Casters.Count];
        for (var i = 0; i < circles.Length; ++i)
        {
            circles[i] = magma.Casters[i].Origin;
        }
        hints.AddForbiddenZone(new SDThrownIntoMagma(push[0].Origin, circles), push[0].Activation);
    }

    // "Standing here, the push carries you through a Magma circle as it goes off." Magma lands with the push 16.6y of
    // its 18 along, so the last stretch of the path is tested, not the landing alone. A circle is its 8y and the toon's
    // 0.5y, and half a yalm of doubt about the start, which the push levers up: half a yalm 6y from Lesath is 2y at the
    // landing, and next to its centre the push could go anywhere.
    private sealed class SDThrownIntoMagma(WPos origin, WPos[] circles) : ShapeDistance
    {
        private const float PathFrom = 14f;
        private const float PathTo = PushDistance + 0.5f;
        private const float Radius = 8.5f;
        private const float StartDoubt = 0.5f;

        public override float Distance(WPos p)
        {
            var off = p - origin;
            var length = off.Length();
            if (length < 0.5f)
            {
                return -1f;
            }
            var dir = off / length;
            var from = p + PathFrom * dir;
            var radius = Radius + StartDoubt * (length + PushDistance) / length;
            var d = float.MaxValue;
            for (var i = 0; i < circles.Length; ++i)
            {
                var along = Math.Clamp((circles[i] - from).Dot(dir), 0f, PathTo - PathFrom);
                d = Math.Min(d, (circles[i] - (from + along * dir)).Length() - radius);
            }
            return d;
        }
    }
}

sealed class LesathStates : StateMachineBuilder
{
    public LesathStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<MoltenSilk>()
            .ActivateOnEnter<MoltenSilkRing>()
            .ActivateOnEnter<Magma>()
            .ActivateOnEnter<FlyingPress>()
            .ActivateOnEnter<Silkscreen>()
            .ActivateOnEnter<DeadlyThrust>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7726u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Lesath(WorldState ws, Actor primary) : EurekaNM(ws, primary)
{
    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.BirdEater));
    }
}
