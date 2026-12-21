// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Criterion.C01AMT.C013PariOfPlenty;

// TODO
//  - Complete the end of the timeline (needs an enrage log); add cleaves to the towers
//  - FireFlight and WheelOfFableFlight: find out who gets the stack; an enum for left and right; an initial AOE for the cleaves
//  - Pari's Curse: add stack and spread AOEs; remove gridMap if possible

class HeatBurst(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.HeatBurst);

class FireOfVictory(ModuleBase module) : Components.BaitAwayCast(module, (uint)AID.FireOfVictory, 4f, true, true, true);

class RedCrystals(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.BurningGleam, new AOEShapeCross(40, 5), 3);

class RedCrystals2 : Components.SimpleAOEs
{
    public RedCrystals2(ModuleBase module) : base(module, (uint)AID.BurningGleam, new AOEShapeCross(40, 5), 2)
    {
        Color = Colors.Danger;
    }
}

class KindleFlameStackIcon(ModuleBase module) : Components.StackTogether(module, (uint)IconID.StackIcon, 5, 6)
{
    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var target in Targets)
        {
            Arena.ZoneCircleOutline(target.Position, Radius, Colors.Safe);
        }
    }
}

[ModuleInfo(Group = ModuleGroup.CFC, GroupID = 1079u, CFCID = 1079u, NameID = 14274u, PrimaryActorOID = (uint)OID.PariOfPlenty, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Equilius (ported from BMR)")]
[SkipLocalsInit]
public sealed class PariOfPlenty(WorldState ws, Actor primary) : ModuleBase(ws, primary, new(-760f, -805f), new ArenaBoundsSquare(20f));