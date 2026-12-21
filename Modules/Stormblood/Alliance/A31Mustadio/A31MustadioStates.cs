// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Alliance.A31Mustadio;

class A31MustadioStates : StateMachineBuilder
{
    public A31MustadioStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<EnergyBurst>()
            .ActivateOnEnter<ArmShot>()
            .ActivateOnEnter<LegShot>()
            .ActivateOnEnter<LeftHandgonne>()
            .ActivateOnEnter<RightHandgonne>()
            .ActivateOnEnter<SatelliteBeam>()
            .ActivateOnEnter<Compress>()
            .ActivateOnEnter<BallisticSpread>()
            .ActivateOnEnter<Analysis>();
    }
}
