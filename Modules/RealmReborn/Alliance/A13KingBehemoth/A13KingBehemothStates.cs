// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.RealmReborn.Alliance.A13KingBehemoth;

class A13KingBehemothStates : StateMachineBuilder
{
    public A13KingBehemothStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<EclipticMeteor>()
            .ActivateOnEnter<SelfDestruct>()
            .ActivateOnEnter<CharybdisAOE>();
    }
}
