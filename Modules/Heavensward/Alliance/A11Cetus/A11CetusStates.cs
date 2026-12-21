// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Heavensward.Alliance.A11Cetus;

class A11CetusStates : StateMachineBuilder
{
    public A11CetusStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ElectricSwipe>()
            .ActivateOnEnter<BodySlam>()
            .ActivateOnEnter<Immersion>()
            .ActivateOnEnter<ElectricWhorl>()
            .ActivateOnEnter<ExpulsionAOE>()
            .ActivateOnEnter<ExpulsionKnockback>()
            .ActivateOnEnter<BiteAndRun>();
    }
}
