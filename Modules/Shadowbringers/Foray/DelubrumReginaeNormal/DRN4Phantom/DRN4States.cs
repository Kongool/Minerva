// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Shadowbringers.Foray.DelubrumReginae.DRN4Phantom;

sealed class DRN4PhantomStates : StateMachineBuilder
{
    public DRN4PhantomStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<ArenaChange>()
            .ActivateOnEnter<MaledictionOfAgony>()
            .ActivateOnEnter<SwirlingMiasma>()
            .ActivateOnEnter<UndyingHatred>()
            .ActivateOnEnter<VileWave>()
            .ActivateOnEnter<CreepingMiasma>();
    }
}
