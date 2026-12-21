// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Heavensward.Alliance.A35Diabolos;

class A35DiabolosStates : StateMachineBuilder
{
    public A35DiabolosStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Nightmare>()
            .ActivateOnEnter<NightTerror>()
            .ActivateOnEnter<RuinousOmen1>()
            .ActivateOnEnter<RuinousOmen2>()
            .ActivateOnEnter<UltimateTerror>();
    }
}
