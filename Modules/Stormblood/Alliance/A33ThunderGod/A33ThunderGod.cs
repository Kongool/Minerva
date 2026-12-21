// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Alliance.A33ThunderGod;

// The two rings each have their own cast and fire in either order, so each is drawn from its own cast.
// BossmodReborn's concentric sequence starts on the circle only, and a donut-first zone then never clears.
sealed class HallowedBoltCircle(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HallowedBolt1, 15f);
sealed class HallowedBoltDonut(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HallowedBolt2, new AOEShapeDonut(15f, 30f));

[ModuleInfo(CFCID = 636u, NameID = 7899u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "The Combat Reborn Team (ported from BMR)")] //7917
public class A33ThunderGod(WorldState ws, Actor primary) : ModuleBase(ws, primary, new(-600, -600), arena)
{
    private static readonly ArenaBoundsCustom arena = new([new Circle(new(-612.5f, -578.4f), 10), new Circle(new(-587.5f, -578.4f), 10), new Circle(new(-575, -600), 10), new Circle(new(-587.5f, -621.5f), 10), new Circle(new(-612.5f, -621.5f), 10), new Circle(new(-625, -600), 10), new Donut(new(-600, -600), 20, 27)]);

    protected override void DrawEnemies(int pcSlot, Actor pc)
    {
        Arena.Actor(PrimaryActor);
        Arena.Actors(Enemies((uint)OID.EphemeralKnight));
    }
}
