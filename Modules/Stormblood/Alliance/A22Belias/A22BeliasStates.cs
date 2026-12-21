// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Alliance.A22Belias;

class A22BeliasStates : StateMachineBuilder
{
    public A22BeliasStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<TimeEruption>()
            .ActivateOnEnter<TimeBomb2>()
            .ActivateOnEnter<Eruption>()
            .ActivateOnEnter<FireIV>();
    }
}
