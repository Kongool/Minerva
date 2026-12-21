// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.RealmReborn.Alliance.A12Thanatos;

class A12ThanatosStates : StateMachineBuilder
{
    public A12ThanatosStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<BlackCloud>()
            .ActivateOnEnter<Cloudscourge>()
            .ActivateOnEnter<VoidFireII>()
            .ActivateOnEnter<AstralLight>();
    }
}
