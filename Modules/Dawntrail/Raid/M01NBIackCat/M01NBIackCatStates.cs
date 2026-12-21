// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Raid.M01NBlackCat;

sealed class M01NBlackCatStates : StateMachineBuilder
{
    public M01NBlackCatStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ArenaChanges>()
            .ActivateOnEnter<ElevateAndEviscerate>()
            .ActivateOnEnter<ElevateAndEviscerateHint>()
            .ActivateOnEnter<ElevateAndEviscerateImpact>()
            .ActivateOnEnter<BloodyScratch>()
            .ActivateOnEnter<Mouser>()
            .ActivateOnEnter<OneTwoPaw>()
            .ActivateOnEnter<BlackCatCrossing>()
            .ActivateOnEnter<BiscuitMaker>()
            .ActivateOnEnter<Clawful>()
            .ActivateOnEnter<Shockwave>()
            .ActivateOnEnter<PredaceousPounce>()
            .ActivateOnEnter<GrimalkinGale>()
            .ActivateOnEnter<Overshadow>();
    }
}
