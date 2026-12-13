// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Foray.Hydatos.Daphne;

public enum OID : uint
{
    Boss = 0x2744, // R6.875, x1
    Tentacle = 0x276E, // R7.2
    FarTentacle = 0x276C, // R7.2; four of them 20y to 30y out from Daphne, not in BossmodReborn
    Gorpokkur = 0x26BA, // R1.0-3.0
    Helper1 = 0x276A,
    Helper2 = 0x276B
}

public enum AID : uint
{
    AutoAttack1 = 14926, // Boss->player, no cast, single-target
    AutoAttack2 = 15223, // Gorpokkur->player, no cast, single-target

    SpellwindCast = 15031, // Boss->self, 4.0s cast, single-target
    SpellwindAOE = 15032, // Helper1->location, no cast, range 40 circle
    Upburst = 15025, // Tentacle->self, 3.5s cast, range 8 circle
    RoilingReach = 15029, // Boss->self, 4.5s cast, range 32 width 7 cross
    Wallop = 15027, // Tentacle->self, 4.0s cast, range 50 width 7 rect
    WallopFar = 15026, // FarTentacle->self, 5.0s cast, range 50 width 7 rect; not in BossmodReborn
    ChillingGlare = 15030, // Boss->self, 4.0s cast, range 40 circle
    NetherwaterVisual = 15037, // Boss->self, 6.0s cast, single-target
    Netherwater = 15033, // Helper2->player, no cast, range 6 circle

    Tentacle = 15034, // Boss->self, no cast, single-target
    TentacleFinish = 15044, // Tentacle->self, no cast, single-target

    Mutation = 15142, // Gorpokkur->self, 5.0s cast, single-target
    Spiritus = 15417 // Gorpokkur->self, 3.0s cast, range 5 60-degree cone
}

public enum IconID : uint
{
    Stackmarker = 62 // player->self
}

class Spellwind(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.SpellwindCast);
class Upburst(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Upburst, 8f);
class RoilingReach(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.RoilingReach, new AOEShapeCross(32f, 3.5f));
class Wallop(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Wallop, new AOEShapeRect(50f, 3.5f));
// Four Tentacles of another kind come up 20y to 30y out, stand nine seconds, turn, and each hit a line across the fight.
// BossmodReborn has neither them nor the action, so nothing was drawn on 2026-12-12: three lines crossed where the
// party stood and seven of eight toons died (29,000 to 43,000 a line; two toons were under two lines). Hits were
// measured out to 3.6y off the line and the nearest miss at 4.0y, so half a yalm wider than the sheet's 7.
class WallopFar(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.WallopFar, new AOEShapeRect(50f, 4f));
class ChillingGlare(ModuleBase module) : Components.CastGaze(module, (uint)AID.ChillingGlare);
class Netherwater(ModuleBase module) : Components.StackWithIcon(module, (uint)IconID.Stackmarker, (uint)AID.Netherwater, 6, 4.9f, 4, 24);
class Spiritus(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Spiritus, new AOEShapeCone(5, 30f.Degrees()));

class DaphneStates : StateMachineBuilder
{
    public DaphneStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Spellwind>()
            .ActivateOnEnter<Upburst>()
            .ActivateOnEnter<RoilingReach>()
            .ActivateOnEnter<Wallop>()
            .ActivateOnEnter<WallopFar>()
            .ActivateOnEnter<ChillingGlare>()
            .ActivateOnEnter<Netherwater>()
            .ActivateOnEnter<Spiritus>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 639u, NameID = 7967u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "xan, Malediktus (ported from BMR)")]
public class Daphne(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
{
    // fought among Hydatos's own mobs, and BossmodReborn's list of what it does has holes (Daphne's far Tentacles):
    // the cast-bar guess goes on drawing every cast the AID enum above does not name
    protected override bool GuessCoversOthers => true;

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.Gorpokkur));
    }

    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var count = hints.PotentialTargets.Count;
        for (var i = 0; i < count; ++i)
        {
            var e = hints.PotentialTargets[i];
            e.Priority = e.Actor.OID switch
            {
                (uint)OID.Boss => 1,
                _ when e.Actor.InCombat => 0,
                _ => AIHints.Enemy.PriorityUndesirable
            };
        }
    }
}
