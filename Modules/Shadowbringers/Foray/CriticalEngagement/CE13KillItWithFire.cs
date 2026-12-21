// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Shadowbringers.Foray.CriticalEngagement.CE13KillItWithFire;

public enum OID : uint
{
    Boss = 0x2E2F, // R2.25
    RottenMandragora = 0x2E30, // R1.05
    Pheromones = 0x2E31, // R1.5
    Helper = 0x233C
}

public enum AID : uint
{
    AutoAttack = 6499, // Boss->player, no cast, single-target
    Teleport = 20513, // Boss->location, no cast, single-target, teleport

    HarvestFestival = 20511, // Boss->self, 4.0s cast, single-target, visual (summon mandragoras)
    PheromonesVisual1 = 20512, // RottenMandragora->self, no cast, single-target, visual (???)
    PheromonesVisual2 = 20514, // RottenMandragora->location, no cast, single-target, visual (???)
    RancidPheromones = 20515, // RottenMandragora->self, no cast, single-target, visual (???)
    Heartbreak = 20516, // Pheromones->self, no cast, range 4 circle when pheromone is touched
    DeadLeaves = 20517, // Boss->self, 4.0s cast, range 30 circle, visual (recolors)
    TenderAnaphylaxis = 20518, // Helper->self, 4.0s cast, range 30 90-degree cone
    JealousAnaphylaxis = 20519, // Helper->self, 4.0s cast, range 30 90-degree cone
    AnaphylacticShock = 20520, // Helper->self, 4.0s cast, range 30 width 2 rect aoe (borders)
    SplashBomb = 20521, // Boss->self, 4.0s cast, single-target, visual (puddles)
    SplashBombAOE = 20522, // Helper->self, 4.0s cast, range 6 circle puddle
    SplashGrenade = 20523, // Boss->self, 5.0s cast, single-target, visual (stack)
    SplashGrenadeAOE = 20524, // Helper->players, 5.0s cast, range 6 circle stack
    PlayfulBreeze = 20525, // Boss->self, 4.0s cast, single-target, visual (raidwide)
    PlayfulBreezeAOE = 20526, // Helper->self, 4.0s cast, range 60 circle raidwide
    Budbutt = 20527 // Boss->player, 4.0s cast, single-target, tankbuster
}

public enum SID : uint
{
    TenderAnaphylaxis = 2301, // Helper->player, extra=0x0
    JealousAnaphylaxis = 2302 // Helper->player, extra=0x0
}

sealed class Pheromones(ModuleBase module) : Components.Voidzone(module, 4f, GetVoidzones, 3f)
{
    private static List<Actor> GetVoidzones(ModuleBase module) => module.Enemies((uint)OID.Pheromones);
}

/// <summary>
/// Dead Leaves gives each player the colour of the quadrant they stand in; the same colour again hits hard, the other
/// barely. Each player is shown only the quadrants of the colour they carry, and none before their first.
/// A colour is held until the next round replaces it, and the quadrants are a full 90 degrees.
/// </summary>
sealed class DeadLeaves(ModuleBase module) : Components.GenericAOEs(module, default, "Go to different color!")
{
    private static readonly AOEShapeCone Quadrant = new(30f, 45f.Degrees());

    private BitMask tender;
    private BitMask jealous;
    private readonly List<AOEInstance> tenderAOEs = [];
    private readonly List<AOEInstance> jealousAOEs = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
        => CollectionsMarshal.AsSpan(this.tender[slot] ? this.tenderAOEs : this.jealous[slot] ? this.jealousAOEs : []);

    public override void OnStatusGain(Actor actor, ref ActorStatus status) => this.Mark(actor, status.ID, true);

    public override void OnStatusLose(Actor actor, ref ActorStatus status) => this.Mark(actor, status.ID, false);

    public override void OnCastStarted(Actor caster, ActorCastInfo cast)
    {
        var list = cast.Action.ID switch
        {
            (uint)AID.TenderAnaphylaxis => this.tenderAOEs,
            (uint)AID.JealousAnaphylaxis => this.jealousAOEs,
            _ => null,
        };
        var origin = cast.LocXZ != default ? cast.LocXZ : caster.Position;
        list?.Add(new(Quadrant, origin, cast.Rotation, Module.CastFinishAt(cast)));
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo cast)
    {
        if (cast.Action.ID is (uint)AID.TenderAnaphylaxis or (uint)AID.JealousAnaphylaxis)
        {
            this.tenderAOEs.Clear();
            this.jealousAOEs.Clear();
        }
    }

    private void Mark(Actor actor, uint status, bool held)
    {
        var slot = Raid.FindSlot(actor.InstanceID);
        if (slot < 0)
            return;
        if (status == (uint)SID.TenderAnaphylaxis)
            this.tender[slot] = held;
        else if (status == (uint)SID.JealousAnaphylaxis)
            this.jealous[slot] = held;
    }
}

sealed class AnaphylacticShock(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.AnaphylacticShock, new AOEShapeRect(30f, 1f));
sealed class SplashBomb(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.SplashBombAOE, 6f);
sealed class SplashGrenade(ModuleBase module) : Components.StackWithCastTargets(module, (uint)AID.SplashGrenadeAOE, 6f, 8);
sealed class PlayfulBreeze(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.PlayfulBreeze);
sealed class Budbutt(ModuleBase module) : Components.SingleTargetCast(module, (uint)AID.Budbutt);

sealed class CE13KillItWithFireStates : StateMachineBuilder
{
    public CE13KillItWithFireStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Pheromones>()
            .ActivateOnEnter<DeadLeaves>()
            .ActivateOnEnter<AnaphylacticShock>()
            .ActivateOnEnter<SplashBomb>()
            .ActivateOnEnter<SplashGrenade>()
            .ActivateOnEnter<PlayfulBreeze>()
            .ActivateOnEnter<Budbutt>();
    }
}

[ModuleInfo(Group = ModuleGroup.CriticalEngagement, CFCID = 735u, NameID = 1u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "ported from BossmodReborn")] // bnpcname=9391
public sealed class CE13KillItWithFire(WorldState ws, Actor primary) : ModuleBase(ws, primary, arena.Center, arena)
{
    private static readonly ArenaBoundsCustom arena = new([new Polygon(new(-90f, 700f), 29.5f, 32)]);

    protected override bool CheckPull() => base.CheckPull() && Raid.Player()!.Position.InCircle(Center, 30f);
}
