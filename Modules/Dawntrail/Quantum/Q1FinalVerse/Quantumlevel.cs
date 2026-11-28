// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Quantum.Q1FinalVerse;

sealed class Quantumlevel(ModuleBase module) : ModuleComponent(module)
{
    public uint QuantumLevel;
    private readonly Q1FinalVerse bossmod = (Q1FinalVerse)module;

    // Spinelash, then two sets of lashes 36s and 61s after it, each need one of the tank's long cooldowns and each
    // is announced: the rotation is told to keep them for the calls (2026-11-28 17:15, the tank dead to the second
    // set with only Rampart left).
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
        => hints.TankCooldownsOnCall = true;

    public override void Update()
    {
        if (bossmod.BossEater == null || QuantumLevel == 40u)
        {
            return;
        }
        QuantumLevel = default;
        if (bossmod.BossEater.FindStatus((uint)SID.LightDamageUp) is ActorStatus light)
        {
            QuantumLevel += light.Extra;
        }
        if (Module.PrimaryActor.FindStatus((uint)SID.DarkDamageUp) is ActorStatus dark)
        {
            QuantumLevel += dark.Extra;
        }
        if (Module.PrimaryActor.FindStatus((uint)SID.PhysicalDamageUp) is ActorStatus dmg)
        {
            QuantumLevel += dmg.Extra;
        }
        if (Module.PrimaryActor.FindStatus((uint)SID.FireDamageUp) is ActorStatus fire)
        {
            QuantumLevel += fire.Extra;
        }
        if (Module.PrimaryActor.FindStatus((uint)SID.HPBoost) is ActorStatus hp)
        {
            QuantumLevel += hp.Extra;
        }
    }
}
