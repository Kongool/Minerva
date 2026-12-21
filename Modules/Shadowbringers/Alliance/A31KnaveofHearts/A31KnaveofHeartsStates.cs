// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Shadowbringers.Alliance.A31KnaveofHearts;

sealed class A31KnaveofHeartsStates : StateMachineBuilder
{
    public A31KnaveofHeartsStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ArenaChanges>()
            .ActivateOnEnter<Roar>()
            .ActivateOnEnter<ColossalImpact>()
            .ActivateOnEnter<MagicArtilleryBeta>()
            .ActivateOnEnter<MagicArtilleryAlpha>()
            .ActivateOnEnter<Energy>()
            .ActivateOnEnter<LightLeap>()
            .ActivateOnEnter<BoxSpawn>()
            .ActivateOnEnter<MagicBarrage>()
            .ActivateOnEnter<Lunge>();
    }
}
