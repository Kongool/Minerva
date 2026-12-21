// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Heavensward.Alliance.A33ProtoUltima;

class A33ProtoUltimaStates : StateMachineBuilder
{
    public A33ProtoUltimaStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<WreckingBall>()
            .ActivateOnEnter<AetherochemicalFlare>()
            .ActivateOnEnter<AetherochemicalLaser1>()
            .ActivateOnEnter<AetherochemicalLaser2>()
            .ActivateOnEnter<AetherochemicalLaser3>()
            .ActivateOnEnter<CitadelBuster2>()
            .ActivateOnEnter<FlareStar>()
            .ActivateOnEnter<Rotoswipe>();
    }
}
