// Hand-written from a recording. The variant Ketuduke (CFC 961, actions 35449-35494), which shares its mechanics
// but not its ids with the criterion one (CFC 979/980, actions 35496-35565).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Endwalker.Variant.V3AloaloIsland.V3Ketuduke;

public enum OID : uint
{
    Boss = 0x4091,              // Ketuduke
    Helper = 0x233C,
    SpringCrystal = 0x4092,     // R4.2, casts the Saturate lines and spheres
    SpringCrystal2 = 0x4093,
    AiryBubble = 0x4095,        // R1.3, the bubbles left on the floor
    ZealBlindZozone = 0x4096,
    SummonedApa = 0x4113,       // R2.88, summoned add, hardcasts Water III
    ShatterMarker = 0x1EB936,   // the event object that parks where a shatter line will run
    Matsya = 0x3FE7,            // the NPC standing in, not part of the fight
}

public enum AID : uint
{
    SpringCrystals = 35449,         // Ketuduke->self, 2.7s cast, single-target: summons the crystals
    SaturateSphere = 35452,         // SpringCrystal->self, 2.7s cast, range 8 circle
    SaturateSphereFast = 35453,     // SpringCrystal->self, 0.7s cast, range 8 circle
    SaturateRect = 35454,           // SpringCrystal->self, 2.7s cast, range 76 width 10 rect
    SaturateRectFast = 35455,       // SpringCrystal->self, 0.7s cast, range 76 width 10 rect
    BubbleNetVisual = 35456,        // Ketuduke->self, 4.7s cast, single-target
    BubbleNet = 35457,              // Ketuduke->self, 4.7s cast, range 65 circle: the raidwide
    FlukeTyphoonVisual = 35460,     // Ketuduke->self, 2.7s cast, single-target
    FlukeTyphoon = 35461,           // Ketuduke->self, 4.7s cast, range 40 width 40 rect
    StrewnBubbles = 35462,          // Ketuduke->self, 2.7s cast, single-target
    BlowingBubbles = 35464,         // Ketuduke->self, 2.7s cast, single-target
    Summon = 35470,                 // ZealBlindZozone->self, 2.7s cast, single-target
    HundredLashings = 35479,        // Aloalo Zaratan->self, 15.2s cast, range 60 180-degree cone
    RecedingTwintides = 35485,      // Ketuduke->self, 4.7s cast, range 14 circle: get out
    NearTide = 35486,               // Ketuduke->self, range 14 circle: get out
    EncroachingTwintides = 35487,   // Ketuduke->self, range 8-60 donut: get in
    FarTide = 35488,                // Ketuduke->self, 1.2s cast, range 8-60 donut: get in
    HydrobombVisual = 35489,        // Ketuduke->self, 2.7s cast, single-target
    Hydrobomb = 35490,              // Ketuduke->location, 2.7s cast, range 5 circle puddle
    SphereShatter = 35463,          // Ketuduke->self, range 20 width 10 rect: the shattered sphere's line
    RoarVisual = 35474,             // Ketuduke->self, single-target
    BubbleNetVisual2 = 35475,       // Ketuduke->self, single-target
    BubbleNet2 = 35476,             // Ketuduke->self, range 65 circle: the second raidwide
    UpdraftVisual = 35477,          // Ketuduke->self, single-target
    Updraft = 35478,                // Helper->self, range 35 circle
    AerialShockVisual = 35483,      // Ketuduke->self, single-target
    AerialShock = 35484,            // Helper->self, range 35 circle
    TidalRoarVisual = 35493,        // Ketuduke->self, 4.7s cast, single-target
    TidalRoar = 35494,              // Helper->self, range 100 circle: the raidwide
    WaterIII = 36116,               // SummonedApa->player, 9.7s hardcast, single-target
}

sealed class SaturateSpheres(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.SaturateSphere, (uint)AID.SaturateSphereFast], 8f);
/// <summary>The crystals' lines. The sheet's 76y is the whole line, not the reach, so it is centred on the crystal.</summary>
sealed class SaturateRects(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.SaturateRect, (uint)AID.SaturateRectFast], new AOEShapeRect(38f, 5f, 38f));
sealed class FlukeTyphoon(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.FlukeTyphoon, new AOEShapeRect(40f, 20f));
sealed class Hydrobomb(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Hydrobomb, 5f);

// A Zaratan lifted in a bubble (status 3745) lashes over everyone's heads, by BossmodReborn's module.
sealed class HundredLashings(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HundredLashings, new AOEShapeCone(60f, 90f.Degrees()))
{
    private const uint Bubble = 3745u;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (caster.FindStatus(Bubble) == null)
        {
            base.OnCastStarted(caster, spell);
        }
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == Bubble)
        {
            Casters.RemoveAll(aoe => aoe.ActorID == actor.InstanceID);
        }
    }
}
sealed class BubbleNet(ModuleBase module) : Components.RaidwideCasts(module, [(uint)AID.BubbleNet, (uint)AID.BubbleNet2]);

/// <summary>35y on a 42y floor leaves nowhere to walk to, so both are named, not drawn.</summary>
sealed class WindRaidwides(ModuleBase module) : Components.RaidwideCasts(module, [(uint)AID.Updraft, (uint)AID.AerialShock]);

/// <summary>
/// The alternating lines have no cast bar: an event object parks where each will run, facing its way, six seconds
/// before. The markers stay and fire again, so the clock is wound forward after each volley.
/// </summary>
sealed class SphereShatter(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeRect Shape = new(20f, 5f);

    /// <summary>Seconds from marker spawn to the line landing, measured.</summary>
    private const double Lead = 6.2d;

    private readonly List<AOEInstance> aoes = [];
    private DateTime fires;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(this.aoes);

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.ShatterMarker)
            this.fires = World.FutureTime(Lead);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.SphereShatter)
            this.fires = World.FutureTime(Lead);   // the set repeats while the markers stand
    }

    public override void Update()
    {
        this.aoes.Clear();
        foreach (var marker in World.Actors)
            if (marker.OID == (uint)OID.ShatterMarker && !marker.IsDestroyed)
                this.aoes.Add(new(Shape, marker.Position, marker.Rotation, this.fires));
    }
}
sealed class TidalRoar(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.TidalRoarVisual);

/// <summary>
/// All four tides are the same donut. The sheet calls Receding Twintides and Near Tide 14y circles, but every
/// cast measured spared players inside 8y and caught those past 10y.
/// </summary>
sealed class Tides(ModuleBase module) : Components.SimpleAOEGroups(module,
    [(uint)AID.RecedingTwintides, (uint)AID.NearTide, (uint)AID.EncroachingTwintides, (uint)AID.FarTide],
    new AOEShapeDonut(8f, 60f));

/// <summary>The bubbles left standing on the floor. Radius is the actor's own hitbox.</summary>
sealed class AiryBubble(ModuleBase module) : Components.Voidzone(module, 1.3f, (uint)OID.AiryBubble);

sealed class V3KetudukeStates : StateMachineBuilder
{
    public V3KetudukeStates(ModuleBase module) : base(module)
    {
        this.TrivialPhase()
            .ActivateOnEnter<SaturateSpheres>()
            .ActivateOnEnter<SaturateRects>()
            .ActivateOnEnter<FlukeTyphoon>()
            .ActivateOnEnter<Hydrobomb>()
            .ActivateOnEnter<HundredLashings>()
            .ActivateOnEnter<Tides>()
            .ActivateOnEnter<AiryBubble>()
            .ActivateOnEnter<BubbleNet>()
            .ActivateOnEnter<WindRaidwides>()
            .ActivateOnEnter<SphereShatter>()
            .ActivateOnEnter<TidalRoar>()
            // BossmodReborn's components for what this module was never written for (see V032Ketuduke.cs)
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V032Ketuduke.Hydroblast>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V032Ketuduke.WaterIII>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V032Ketuduke.TidalWave>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V032Ketuduke.Hydrosurge>()
            .ActivateOnEnter<Minerva.Endwalker.VariantCriterion.V03Aloalo.V032Ketuduke.FlukeTyphoonAnila>();
    }
}

/// <summary>
/// The duty puts the same boss in a different room each run, so the centre is a step along the boss's spawn
/// facing: Ketuduke spawns 12y short of its room's middle. The floor is a 21y square.
/// Not covered: Strewn Bubbles and Blowing Bubbles (two tethers not analysed).
/// </summary>
[ModuleInfo(CFCID = 961u, PrimaryActorOID = (uint)OID.Boss, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva, from a recording")]
public sealed class V3Ketuduke(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, (primary.Position + (12f * primary.Rotation.ToDirection())).Quantized(), new ArenaBoundsSquare(21f));
