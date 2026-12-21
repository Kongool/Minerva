// Hand-written from a recording and the action sheets.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Endwalker.Variant.V3AloaloIsland.V3Quaqua;

public enum OID : uint
{
    Boss = 0x40BA,              // Quaqua, R5.25
    Helper = 0x233C,
    AethericCharge = 0x40BB,    // R1.5, spawns in fives and drops the rings
    AnalaFamiliar = 0x4134,     // R1
    DrakeFamiliar = 0x4135,     // R1
    DrakeFamiliarLarge = 0x40BF, // R2.7
    Matsya = 0x3FE7,            // the NPC standing in, not part of the fight
}

public enum AID : uint
{
    ArcaneArmamentsVisual = 35720,  // Quaqua->self, 7.7s cast, single-target: the wind-up for the lines below
    RavagingAxe = 35722,            // AethericCharge->location, range 14 circle
    RingingQuoits = 35723,          // AethericCharge->location, 1.7s cast, range 4-18 donut
    ArcaneArmaments = 35728,        // Quaqua->location, 4.7s cast, single-target
    Rout1 = 35729,                  // Quaqua->location, 4.7s cast, range 45 width 16 rect
    Rout2 = 35730,                  // Quaqua->self, the same rect with NO cast bar: see the Rout component
    ArcaneArmamentsLine = 35731,    // Helper->location, 2.7s cast, range 40 width 10 rect
    HammerLanding = 35725,          // Quaqua->location, 7.7s cast: the first hammer, then it leaps
    HammerLanding2 = 35726,         // the two follow-ups, no cast bar; each also shoves 20y on landing
    MadeMagic = 35732,              // Quaqua->location, 4.7s cast, range 50 circle: the raidwide
    ArcaneArmaments3 = 35743,       // Quaqua->self, single-target
    ElementalImpact = 35744,        // range 14 circle
    FlowingLance = 35745,           // range 24 width 12 cross, 7.7s cast: the first of seven, steps -15 deg
    FlowingLance2 = 36049,          // the same cross from the other helper, stepping +15 deg
    FlowingLance3 = 35746,          // the six repeats from either helper, 0.7s cast each
    ScaldingWavesWide = 35735,      // AnalaFamiliar->location, range 50 width 8 rect
    ScaldingWaves = 35736,          // AnalaFamiliar->location, range 50 width 4 rect, in waves
    VioletStorm = 35733,            // Quaqua->location, 5.2s cast, range 32 120-degree cone
    Howl = 35734,                   // Quaqua->location, 3.7s cast, single-target
    CloudToGroundVisual = 35739,    // DrakeFamiliarLarge->location, 3.7s cast, single-target
    CloudToGroundSlow = 35740,      // DrakeFamiliar->location, 4.7s cast, range 6 circle
    CloudToGroundFast = 35741,      // DrakeFamiliar->location, 0.7s cast, range 6 circle
}

/// <summary>
/// The Aetheric Charges' axe circles and quoit rings, drawn from their tethers at Quaqua's wind-up: a charge's own
/// 1.7s cast is too short to leave a 14y circle. The tether and the wind-up can arrive in either order.
/// </summary>
sealed class ArcaneArmamentsCharges(ModuleBase module) : Components.GenericAOEs(module)
{
    private const uint TetherAxe = 256u;
    private const uint TetherQuoit = 257u;
    private const double AfterWindUp = 4.85d;
    // Dodged only in the last four seconds, which is enough to walk out and keeps melee on the boss until then.
    private const double LeaveSeconds = 4d;
    private static readonly AOEShapeCircle axe = new(14f);
    private static readonly AOEShapeDonut quoit = new(4f, 18f);
    private readonly List<(ulong Charge, AOEInstance AOE)> pending = [];
    private readonly List<AOEInstance> shown = [];
    private DateTime activation;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        shown.Clear();
        var now = World.CurrentTime;
        foreach (var (_, aoe) in pending)
        {
            shown.Add(aoe with { Risky = (aoe.Activation - now).TotalSeconds <= LeaveSeconds });
        }
        return CollectionsMarshal.AsSpan(shown);
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.ArcaneArmamentsVisual:
                pending.Clear();
                activation = Module.CastFinishAt(spell, AfterWindUp);
                foreach (var charge in Module.Enemies((uint)OID.AethericCharge))
                {
                    if (!charge.IsDead)
                    {
                        Announce(charge, charge.Tether.ID);
                    }
                }
                break;
            case (uint)AID.RavagingAxe:
                Set(caster.InstanceID, spell.LocXZ, axe, Module.CastFinishAt(spell));
                break;
            case (uint)AID.RingingQuoits:
                Set(caster.InstanceID, spell.LocXZ, quoit, Module.CastFinishAt(spell));
                break;
        }
    }

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        if (activation != default && source.OID == (uint)OID.AethericCharge)
        {
            Announce(source, tether.ID);
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.RavagingAxe or (uint)AID.RingingQuoits)
        {
            pending.RemoveAll(p => p.Charge == caster.InstanceID);
            if (pending.Count == 0)
            {
                activation = default;
            }
        }
    }

    public override void Update()
    {
        // a charge that never fired (the boss died first): gone two seconds after its time
        if (pending.Count != 0)
        {
            var stale = World.CurrentTime.AddSeconds(-2d);
            pending.RemoveAll(p => p.AOE.Activation < stale);
            if (pending.Count == 0)
            {
                activation = default;
            }
        }
    }

    private void Announce(Actor charge, uint tetherID)
    {
        AOEShape? shape = tetherID switch
        {
            TetherAxe => axe,
            TetherQuoit => quoit,
            _ => null
        };
        if (shape != null)
        {
            Set(charge.InstanceID, charge.Position, shape, activation);
        }
    }

    private void Set(ulong charge, WPos position, AOEShape shape, DateTime at)
    {
        var entry = (charge, new AOEInstance(shape, position, default, at));
        var index = pending.FindIndex(p => p.Charge == charge);
        if (index >= 0)
        {
            pending[index] = entry;
        }
        else
        {
            pending.Add(entry);
        }
    }
}

/// <summary>The cast sweep; its three repeats have no cast bar and are drawn by <see cref="RoutRepeats"/>.</summary>
sealed class Rout(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.Rout1, (uint)AID.Rout2], new AOEShapeRect(45f, 8f));

/// <summary>
/// Rout's sweeps, drawn from the four line casts that mark them: each sweep has its line's origin and angle, in
/// the same order, and comes after the line's own zone is gone. The sweep is 16 wide where the line is 10.
/// </summary>
sealed class RoutRepeats(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeRect sweep = new(45f, 8f);
    // seconds from each line's cast start to its sweep
    private static readonly float[] SweepAfterLine = [4.96f, 5.44f, 6.06f, 6.82f];
    private readonly List<AOEInstance> sweeps = [];
    private bool armed;
    private int lines;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(sweeps);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.ArcaneArmaments:
                armed = true;
                lines = 0;
                sweeps.Clear();
                break;
            case (uint)AID.ArcaneArmamentsLine when armed:
                var wait = SweepAfterLine[Math.Min(lines, SweepAfterLine.Length - 1)] - spell.ElapsedTime;
                ++lines;
                sweeps.Add(new(sweep, spell.LocXZ, spell.Rotation, World.FutureTime(Math.Max(wait, 0f))));
                break;
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.Rout1 or (uint)AID.Rout2 && sweeps.Count != 0)
        {
            sweeps.RemoveAt(0);
            if (sweeps.Count == 0 && lines >= SweepAfterLine.Length)
            {
                armed = false;
            }
        }
    }

    public override void Update()
    {
        // a sweep that never came (the boss died mid-set): gone three seconds after its time
        if (sweeps.Count != 0)
        {
            var stale = World.CurrentTime.AddSeconds(-3d);
            if (sweeps.RemoveAll(aoe => aoe.Activation < stale) != 0 && sweeps.Count == 0)
            {
                armed = false;
            }
        }
    }
}
sealed class ArcaneArmamentsLine(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ArcaneArmamentsLine, new AOEShapeRect(40f, 5f));
sealed class VioletStorm(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.VioletStorm, new AOEShapeCone(32f, 60f.Degrees()));
sealed class MadeMagic(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.MadeMagic);

/// <summary>The hammer's damage; the shove that follows it is <see cref="HammerLanding"/>.</summary>
sealed class HammerBlow(ModuleBase module) : Components.RaidwideCasts(module, [(uint)AID.HammerLanding, (uint)AID.HammerLanding2]);

/// <summary>
/// Three hammer landings, each a 20y shove from where Quaqua lands after its leap, not from where it cast.
/// It lands where its facing crosses a 15y ring round the room's middle. The follow-ups have no cast bar and are
/// read from the cast event, which carries the new facing. The wall is solid, so the shove is only drawn.
/// </summary>
sealed class HammerLanding(ModuleBase module) : Components.GenericKnockback(module, stopAtWall: true)
{
    private const float Distance = 20f;

    /// <summary>The ring the three landing spots sit on, measured out from the middle of the room.</summary>
    private const float Ring = 15f;

    /// <summary>Cast event to the shove: a 0.63s leap, then the push a quarter second after landing.</summary>
    private const double Shove = 0.9d;

    private readonly List<Knockback> shoves = [];
    private WPos origin;
    private DateTime lands;

    /// <summary>The boss can still turn while the cast runs, so its facing is re-read every frame.</summary>
    private bool leaping;

    public override ReadOnlySpan<Knockback> ActiveKnockbacks(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.shoves);

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID == (uint)AID.HammerLanding)
        {
            this.lands = Module.CastFinishAt(cast, Shove);
            this.leaping = true;
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is not ((uint)AID.HammerLanding or (uint)AID.HammerLanding2))
            return;

        var from = spell.SourcePos == default ? caster.Position : new WPos(spell.SourcePos.X, spell.SourcePos.Z);
        this.origin = Landing(from, spell.Rotation);
        this.lands = World.FutureTime(Shove);
        this.leaping = false;
        ++this.NumCasts;
    }

    public override void Update()
    {
        this.shoves.Clear();
        if (this.lands == default)
            return;

        if (World.CurrentTime > this.lands.AddSeconds(1d))
        {
            this.lands = default;
            return;
        }

        var boss = Module.PrimaryActor;
        this.shoves.Add(new(this.leaping ? Landing(boss.Position, boss.Rotation) : this.origin, Distance, this.lands));
    }

    /// <summary>Where the leap ends: along the given facing, out to the ring the landing spots sit on.</summary>
    private WPos Landing(WPos from, Angle rot)
    {
        var dir = rot.ToDirection();
        var rel = from - Module.Center;
        var along = rel.Dot(dir);
        var disc = (along * along) - rel.LengthSq() + (Ring * Ring);
        return disc <= 0f ? from + (Ring * dir) : from + ((MathF.Sqrt(disc) - along) * dir);
    }
}

sealed class ElementalImpact(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ElementalImpact, 14f);
/// <summary>
/// Two counter-rotating crosses, seven positions each. Drawn as a rotation from the first cast, because each
/// repeat telegraphs for only 0.7s.
/// </summary>
sealed class FlowingLance(ModuleBase module) : Components.GenericRotatingAOE(module)
{
    private static readonly AOEShapeCross Shape = new(24f, 6f);

    /// <summary>The opening cast plus its six repeats.</summary>
    private const int Casts = 7;

    /// <summary>Measured between resolves across all three sets: 2.0 to 2.2.</summary>
    private const double Step = 2.1d;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        var increment = spell.Action.ID switch
        {
            (uint)AID.FlowingLance => -15f.Degrees(),
            (uint)AID.FlowingLance2 => 15f.Degrees(),
            _ => default
        };

        if (increment != default)
            this.Sequences.Add(new(Shape, caster.Position, spell.Rotation, increment, Module.CastFinishAt(spell), Step, Casts));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.FlowingLance or (uint)AID.FlowingLance2 or (uint)AID.FlowingLance3)
            this.AdvanceSequence(caster.Position, spell.Rotation, World.CurrentTime);
    }
}

sealed class ScaldingWavesWide(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ScaldingWavesWide, new AOEShapeRect(25f, 4f, 25f));

/// <summary>
/// The narrow waves have no cast, icon or tether: each parked familiar stands still and fires along its own
/// facing, so the line is drawn from the actor. Nothing announces the end either, so it is timed out.
/// </summary>
sealed class ScaldingWaves(ModuleBase module) : Components.GenericAOEs(module)
{
    /// <summary>The line runs both ways from the familiar, not the sheet's 50y forward.</summary>
    private static readonly AOEShapeRect Shape = new(25f, 2f, 25f);

    /// <summary>Measured gap between waves.</summary>
    private const double Cadence = 2.1d;

    /// <summary>How long after a shot the row is still assumed to be firing.</summary>
    private const double Grace = 3.5d;

    private readonly List<AOEInstance> aoes = [];
    private DateTime nextShot, until;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.aoes);

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.ScaldingWaves or (uint)AID.ScaldingWavesWide)
        {
            this.nextShot = World.FutureTime(Cadence);
            this.until = World.FutureTime(Grace);
        }
    }

    public override void Update()
    {
        this.aoes.Clear();
        if (World.CurrentTime > this.until)
            return;

        foreach (var familiar in Module.Enemies((uint)OID.AnalaFamiliar))
            if (!familiar.IsDeadOrDestroyed)
                this.aoes.Add(new(Shape, familiar.Position, familiar.Rotation, this.nextShot));
    }
}

/// <summary>The drakes' fast and slow circles, grouped because they land in waves.</summary>
sealed class CloudToGround(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.CloudToGroundSlow, (uint)AID.CloudToGroundFast], 6f);

sealed class V3QuaquaStates : StateMachineBuilder
{
    public V3QuaquaStates(ModuleBase module) : base(module)
    {
        this.TrivialPhase()
            .ActivateOnEnter<ArcaneArmamentsCharges>()
            .ActivateOnEnter<Rout>()
            .ActivateOnEnter<RoutRepeats>()
            .ActivateOnEnter<ArcaneArmamentsLine>()
            .ActivateOnEnter<VioletStorm>()
            .ActivateOnEnter<CloudToGround>()
            .ActivateOnEnter<MadeMagic>()
            .ActivateOnEnter<HammerBlow>()
            .ActivateOnEnter<HammerLanding>()
            .ActivateOnEnter<ElementalImpact>()
            .ActivateOnEnter<FlowingLance>()
            .ActivateOnEnter<ScaldingWavesWide>()
            .ActivateOnEnter<ScaldingWaves>()
            // BossmodReborn's components for what this module was never written for (see V031Quaqua.cs)
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V031Quaqua.ArcaneIntervention>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V031Quaqua.ArcanePursuit>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V031Quaqua.ArcaneArmamentsPoison>();
    }
}

/// <summary>
/// Quaqua is fought in a different room each run and spawns on the room's centre, so the arena is centred on
/// the boss. The floor is round, its wall measured 24.2y out.
/// Not covered: Howl and the drakes' Cloud to Ground visual, both single-target on the sheet.
/// </summary>
[ModuleInfo(CFCID = 961u, PrimaryActorOID = (uint)OID.Boss, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva, from a recording")]
public sealed class V3Quaqua(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, primary.Position.Quantized(), new ArenaBoundsCircle(24f));
