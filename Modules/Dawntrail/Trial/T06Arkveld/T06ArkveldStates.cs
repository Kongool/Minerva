// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Trial.T06Arkveld;

[SkipLocalsInit]
sealed class GuardianArkveldStates : StateMachineBuilder
{
    public GuardianArkveldStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Roar>()
            .ActivateOnEnter<ForgedFury>()
            .ActivateOnEnter<ChainbladeBlowLines>()
            .ActivateOnEnter<WyvernsRadianceCleave>()
            .ActivateOnEnter<GuardianResonanceRect>()
            .ActivateOnEnter<Rush>()
            .ActivateOnEnter<Concentric1>()
            .ActivateOnEnter<Concentric2>()
            .ActivateOnEnter<Concentric3>()
            .ActivateOnEnter<Concentric4>()
            .ActivateOnEnter<WyvernsOuroblade>()
            .ActivateOnEnter<SteeltailThrust>()
            .ActivateOnEnter<WildEnergy>()
            .ActivateOnEnter<ChainbladeCharge>()
            .ActivateOnEnter<ResonanceTowerSmall>()
            .ActivateOnEnter<ResonanceTowerLarge>()
            .ActivateOnEnter<CrackedCrystalSmall>()
            .ActivateOnEnter<CrackedCrystalLarge>()
            .ActivateOnEnter<WyvernsVengeance>()
            .ActivateOnEnter<WyvernsWealAOE>()  // the casted rect telegraph
            .ActivateOnEnter<WyvernsWealPulses>()
            .ActivateOnEnter<WyvernsWealIrregularCastLane>();
    }
}
