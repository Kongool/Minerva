// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Stormblood.Raid.O1NAlteRoite;

sealed class O1NAlteRoiteStates : StateMachineBuilder
{
    public O1NAlteRoiteStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<Roar>()
            .ActivateOnEnter<ThinIce>()
            .ActivateOnEnter<Charybdis>()
            .ActivateOnEnter<TwinBoltTetheredBuster>()
            .ActivateOnEnter<BreathwingKB>()
            .ActivateOnEnter<ClampAOE>()
            .ActivateOnEnter<ClampKB>()
            .ActivateOnEnter<DownburstKB>()
            .ActivateOnEnter<DownburstTornado>()
            .ActivateOnEnter<FireOrbsTimedFollowAOE>()
            .ActivateOnEnter<TwinBoltAOE>()
            .ActivateOnEnter<BlazeLevinStackSpread>()
;
    }
}
