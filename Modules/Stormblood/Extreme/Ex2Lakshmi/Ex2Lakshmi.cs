// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Extreme.Ex2Lakshmi;

class Ex2LakshmiStates : StateMachineBuilder
{
    public Ex2LakshmiStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<InnerDemonsGaze>()
            .ActivateOnEnter<InnerDemonsAOE>()
            .ActivateOnEnter<ThePallOfLight>()
            .ActivateOnEnter<DivineDenial>();
    }
}
