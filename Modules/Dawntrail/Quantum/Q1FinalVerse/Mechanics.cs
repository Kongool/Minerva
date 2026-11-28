// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt). Auto-ported by tools/port_bmr_module.py;
// review the MANUAL/MISSING items the porter reported (arena bounds, any unmapped components).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Minerva;

namespace Minerva.Dawntrail.Quantum.Q1FinalVerse;

[SkipLocalsInit]
sealed class BladeOfFirstLight(ModuleBase module) : Components.SimpleAOEGroups(module, [(uint)AID.BladeOfFirstLight1, (uint)AID.BladeOfFirstLight2], new AOEShapeRect(30f, 7.5f));
[SkipLocalsInit]
sealed class Eruption(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.Eruption, 6f);
[SkipLocalsInit]
sealed class UnholyDarkness(ModuleBase module) : Components.RaidwideCasts(module, [(uint)AID.UnholyDarkness1, (uint)AID.UnholyDarkness2]);
[SkipLocalsInit]
sealed class SelfDestruct(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.SelfDestruct);
[SkipLocalsInit]
sealed class ManifoldLashingsTail(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.ManifoldLashingsEnd, new AOEShapeRect(42f, 4.5f));
[SkipLocalsInit]
// Priority 1, not BMR's default 0: this component runs after the pools' own priorities and put the add back level
// with the bosses, so it was never named to the rotation as the thing to kill. The add from the window Spinelash
// breaks stood among the party from 102s and was first targeted at 104-109s, by three of four toons, and lived 35s
// (2026-11-28 15:47).
sealed class Vodoriga(ModuleBase module) : Components.Adds(module, (uint)OID.VodorigaMinion, 1, forbidDots: true);

[SkipLocalsInit]
sealed class ChainsOfCondemnation(ModuleBase module) : Components.StayMove(module, 2d)
{
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID is (uint)AID.ChainsOfCondemnation1 or (uint)AID.ChainsOfCondemnation2)
            Array.Fill(PlayerStates, new(Requirement.Stay2, Module.CastFinishAt(spell, 0.1d)));
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ChainsOfCondemnation && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            PlayerStates[slot] = default;
            var party = Raid.WithSlot(true, false, false);
            for (var i = 0; i < party.Length; ++i)
            {
                if (party[i].Item2.IsDead)
                    PlayerStates[party[i].Item1] = default;
            }
        }
    }
}

[SkipLocalsInit]
sealed class BallOfFireBait(ModuleBase module) : Components.GenericBaitAway(module, centerAtTarget: true)
{
    private static readonly AOEShapeCircle _circle = new(6f);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.BallOfFireVisual1:
            case (uint)AID.BallOfFireVisual2:
                CurrentBaits.Clear();
                var party = Raid.WithoutSlot(false, true, true);
                var activation = Module.CastFinishAt(spell, 0.1d);
                for (var i = 0; i < party.Length; ++i)
                    CurrentBaits.Add(new(Module.PrimaryActor, party[i], _circle, activation));
                break;
            case (uint)AID.BallOfFire:
                CurrentBaits.Clear();
                break;
        }
    }

    public override void AddHints(int slot, Actor actor, TextHints hints) { }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) { }
}

[SkipLocalsInit]
sealed class SearingChain(ModuleBase module) : Components.Chains(module, (uint)TetherID.SearingChains, chainLength: 20f)
{
    // The community way (Fae Fiyaa's "uptime" markers, HANDOFF 2026-11-28 14:40), not BMR's "run from your partner":
    // from the mark the party stacks in the middle, and at the tether each toon runs to a marker of its own by role.
    // The four ways out diverge, so a chain between any support and any damage dealer is over twenty yalms long within
    // about two seconds (a chain still whole at 3.7s burns both ends for 212k, 2026-11-28 14:17), and no two markers
    // share a row or column of a cross. The toon is bound 4.6s after the tether and its own cross lands at 5.7s, so it
    // stands on its marker for the last seconds and can cast. Roles, then ids, decide; every client agrees.
    private static readonly WDir TankSpot = new(-10f, -13.5f), HealerSpot = new(-17f, 6.75f), MeleeSpot = new(16f, -6.25f), RangedSpot = new(10f, 13.5f);
    private const double MarkToTether = 4d, BreakSeconds = 3d, CrossSeconds = 5.7d;
    private readonly Actor?[] _partner = new Actor?[PartyState.MaxSlots];
    private DateTime _marked, _tethered;

    private bool Stacking => _marked != default && _tethered < _marked && World.CurrentTime <= _marked.AddSeconds(MarkToTether + 1.5d);
    private bool Running => _tethered != default && World.CurrentTime <= _tethered.AddSeconds(CrossSeconds + 1.5d);

    /// <summary>From the mark until the crosses have landed.</summary>
    public bool Active => Stacking || Running;

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.SearingChains && !Active)
            _marked = World.CurrentTime;
    }

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        base.OnTethered(source, tether);
        if (tether.ID != TID || World.Actors.Find(tether.Target) is not Actor target)
            return;
        Set(source.InstanceID, target);
        Set(target.InstanceID, source);
        _tethered = World.CurrentTime;
    }

    public override void OnUntethered(Actor source, in ActorTetherInfo tether)
    {
        base.OnUntethered(source, tether);
        if (tether.ID != TID)
            return;
        Set(source.InstanceID, null);
        Set(tether.Target, null);
    }

    private void Set(ulong id, Actor? partner)
    {
        var slot = Raid.FindSlot(id);
        if (slot >= 0 && slot < _partner.Length)
            _partner[slot] = partner;
    }

    private static bool Support(Actor a) => a.Role is Role.Tank or Role.Healer;

    // tanks before healers, melee before ranged, then by id
    private static int Order(Actor a) => a.Role switch { Role.Tank or Role.Melee => 0, _ => 1 };

    /// <summary>The toon's marker once the chains are on: two supports and two damage dealers, or four by id.</summary>
    public WPos? Marker(Actor actor)
    {
        if (!Running)
            return null;
        var party = Raid.WithoutSlot(true, true, true);
        var supports = 0;
        for (var i = 0; i < party.Length; ++i)
            if (Support(party[i]))
                ++supports;
        var byRole = party.Length == 4 && supports == 2;
        var before = 0;
        for (var i = 0; i < party.Length; ++i)
        {
            var p = party[i];
            if (p == actor || byRole && Support(p) != Support(actor))
                continue;
            var first = byRole && Order(p) != Order(actor) ? Order(p) < Order(actor) : p.InstanceID < actor.InstanceID;
            if (first)
                ++before;
        }
        if (byRole)
            return Module.Center + (Support(actor) ? (before == 0 ? TankSpot : HealerSpot) : (before == 0 ? MeleeSpot : RangedSpot));
        return before switch { 0 => Module.Center + TankSpot, 1 => Module.Center + MeleeSpot, 2 => Module.Center + HealerSpot, 3 => Module.Center + RangedSpot, _ => null };
    }

    public bool Chained(int slot) => slot >= 0 && slot < _partner.Length && _partner[slot] != null;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Module.FindComponent<LightAndDark>() is { } pools && pools.MustRefresh(slot))
            return;
        if (Marker(actor) is { } marker)
            hints.AddForbiddenZone(new SDInvertedCircle(marker, 1f), _tethered.AddSeconds(BreakSeconds));
        else if (Stacking)
            hints.AddForbiddenZone(new SDInvertedCircle(Module.Center, 1.5f), _marked.AddSeconds(MarkToTether));
        else if (Chained(slot) && _partner[slot] is Actor p)
            hints.AddForbiddenZone(new SDCircle(p.Position, (p.Position - actor.Position).Length() + 1f), _tethered.AddSeconds(BreakSeconds));
    }
}

[SkipLocalsInit]
sealed class SearingChainCross(ModuleBase module) : Components.GenericBaitAway(module, (uint)AID.SearingChains, centerAtTarget: true)
{
    private static readonly AOEShapeCross _cross = new(50f, 3f);
    private DateTime _warned;

    // Not BMR: the mark (icon 97) comes 9.7s before the crosses, the status BMR waits for only 5.7s. Every toon takes
    // its own cross (74k-102k) and a burn after it, so the earlier the healer knows, the better.
    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.SearingChains)
            _warned = World.FutureTime(9.7d);
    }

    // A toon with a marker is clear of the other three by where the markers lie. Without one (an odd party), BMR's
    // "keep out of every other cross" made four toons shuffle until the crosses landed, so a toon gives way only to
    // toons with a lower id, and only once its own chain is broken.
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (CurrentBaits.Count == 0)
        {
            if (_warned > World.CurrentTime)
                hints.AddPredictedDamage(Raid.WithSlot().Mask(), _warned);
            return;
        }
        var activation = CurrentBaits[0].Activation;
        var chain = Module.FindComponent<SearingChain>();
        if (chain == null || chain.Marker(actor) == null && !chain.Chained(slot))
        {
            var party = Raid.WithoutSlot();
            for (var i = 0; i < party.Length; ++i)
            {
                var p = party[i];
                if (p != actor && p.InstanceID < actor.InstanceID)
                    hints.AddForbiddenZone(new SDCross(p.Position, default, 50f, 3f), activation);
            }
        }
        hints.AddPredictedDamage(Raid.WithSlot().Mask(), activation.AddSeconds(1.1d));
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.SearingChains)
            CurrentBaits.Add(new(Module.PrimaryActor, actor, _cross, World.FutureTime(5.6d), customRotation: default(Angle)));
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            ++NumCasts;
            CurrentBaits.Clear();
        }
    }
}

[SkipLocalsInit]
sealed class Spinelash(ModuleBase module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeRect _line = new(60f, 4f, invertForbiddenZone: true);
    private const float WindowZ = -284f;
    private Actor? _target;
    private DateTime _activation;
    private int _intactWindows = 0b111;

    private static float WindowCenterX(int window) => -614f + window * 14f;

    private bool AimedAtWindow(WPos pos)
    {
        for (var w = 0; w < 3; ++w)
        {
            if ((_intactWindows & (1 << w)) != 0 && MathF.Abs(pos.X - WindowCenterX(w)) < 7f)
                return true;
        }
        return false;
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        if (_target == null || _target == actor)
            return [];
        var origin = new WPos(_target.Position.X, Module.PrimaryActor.Position.Z);
        return new AOEInstance[1] { new(_line, origin, default, _activation, Colors.SafeFromAOE) };
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (_target == null)
            return;
        if (_target == actor)
            hints.Add("Aim for a window!", !AimedAtWindow(actor.Position));
        else
        {
            var aoes = ActiveAOEs(slot, actor);
            if (aoes.Length != 0)
                hints.Add("Share the charge!", !aoes[0].Check(actor.Position));
        }
    }

    // Not BMR, which brings the others into the line in no order and tells the marked toon to "aim for a window".
    // Spinelash is a wild charge from Grief's edge: whoever stands nearest the boss takes over two million before
    // mitigation (Saar 2.41M in front of Korha, 2026-11-28 13:55; Korha 3.2M-3.4M alone), the rest 165k-340k each. The
    // community way (HANDOFF 2026-11-28 14:40): the whole party on one window's line, the tank in front under an
    // invulnerability, and the window breaking is the plan. So: the left window first, then the right, then the
    // middle; the tank nearest the boss, everyone else four and a half yalms behind it; and the hit announced from
    // the mark, ten seconds ahead, as a tankbuster on the tank and a raidwide on all. The invulnerability is the
    // rotation's to press.
    private const float FrontZ = -311f, BehindZ = -306.5f;

    /// <summary>From the mark until the charge has landed.</summary>
    public bool Active => _target != null;

    private int Window()
    {
        ReadOnlySpan<int> order = [0, 2, 1];
        foreach (var w in order)
            if ((_intactWindows & (1 << w)) != 0)
                return w;
        return -1;
    }

    private Actor? Tank()
    {
        Actor? tank = null;
        var party = Raid.WithoutSlot();
        for (var i = 0; i < party.Length; ++i)
            if (party[i].Role == Role.Tank && (tank == null || party[i].InstanceID < tank.InstanceID))
                tank = party[i];
        return tank;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_target == null)
            return;
        var tank = Tank();
        if (tank != null && Raid.FindSlot(tank.InstanceID) is var tankSlot and >= 0)
        {
            BitMask front = default;
            front.Set(tankSlot);
            // The invulnerability is asked for here and not at Manifold Lashings 36s later, which is inside its cooldown.
            // It was moved there for an hour on 2026-11-28 and moved back: the rotation spends its 120s mitigation four
            // seconds into the pull, so at 92s this hit (859,999 on the toon in front) met nothing else. "holmgang for
            // spine for now" (the user); the second Spinelash of the fight is not settled.
            hints.AddPredictedDamage(front, _activation, AIHints.PredictedDamageType.Tankbuster, (uint)AID.Spinelash);
            hints.AddPredictedDamage(front, _activation, AIHints.PredictedDamageType.Invulnerability, (uint)AID.Spinelash);
        }
        hints.AddPredictedDamage(Raid.WithSlot().Mask(), _activation, AIHints.PredictedDamageType.Raidwide, (uint)AID.Spinelash);
        if (Module.FindComponent<LightAndDark>() is { } pools && pools.MustRefresh(slot))
            return;
        var window = Window();
        if (window >= 0)
        {
            // due four seconds early: the dodge only walks for a zone within its six seconds, and a toon coming from
            // the far side (27y in the replay) would otherwise arrive half a second before the charge
            hints.AddForbiddenZone(new SDInvertedCircle(new WPos(WindowCenterX(window), actor == tank ? FrontZ : BehindZ), 1f), _activation.AddSeconds(-4d));
            return;
        }
        // no window left: BMR's line through the marked toon
        base.AddAIHints(slot, actor, assignment, hints);
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (_target != pc)
            return;
        var color = AimedAtWindow(pc.Position) ? Colors.Safe : Colors.Danger;
        for (var w = 0; w < 3; ++w)
        {
            if ((_intactWindows & (1 << w)) != 0)
                Arena.AddLine(new WPos(WindowCenterX(w) + 7f, WindowZ), new WPos(WindowCenterX(w) - 7f, WindowZ), color, 2f);
        }
    }

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.Spinelash)
        {
            _target = actor;
            _activation = World.FutureTime(10.5d);
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.Spinelash)
        {
            ++NumCasts;
            _target = null;
        }
    }

    public override void OnMapEffect(byte index, uint state)
    {
        var window = index - 0x18;
        if (window is >= 0 and <= 2 && state == 0x00020001u)
            _intactWindows &= ~(1 << window);
    }
}

[SkipLocalsInit]
sealed class ShackleSpreadHint(ModuleBase module) : Components.GenericStackSpread(module, raidwideOnResolve: false)
{
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID != (uint)AID.ShacklesOfGreaterSanctity)
            return;
        var activation = Module.CastFinishAt(spell);
        var party = Raid.WithoutSlot();
        for (var i = 0; i < party.Length; ++i)
        {
            var p = party[i];
            if (p.Role == Role.Healer)
                Spreads.Add(new(p, 21f, activation));
            else if (p.Role != Role.Tank)
                Spreads.Add(new(p, 8f, activation));
        }
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ShackledHealing)
            Spreads.Clear();
    }
}

[SkipLocalsInit]
sealed class ShackleHint(ModuleBase module) : ModuleComponent(module)
{
    private Actor? _healer;

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ShackledHealing)
            _healer = actor;
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.ShackledHealing && actor == _healer)
            _healer = null;
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (_healer != null)
            Arena.ZoneCircleOutline(_healer.Position, 21f, Colors.Danger);
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (actor != _healer)
            return;
        var count = 0;
        var party = Raid.WithoutSlot();
        for (var i = 0; i < party.Length; ++i)
        {
            var p = party[i];
            if (p != actor && p.Position.InCircle(actor.Position, 21f))
                ++count;
        }
        hints.Add($"Allies in radius: {count}", false);
    }

    public override PlayerPriority CalcPriority(int pcSlot, Actor pc, int playerSlot, Actor player, ref uint customColor)
        => player == _healer ? PlayerPriority.Interesting : PlayerPriority.Irrelevant;
}

[SkipLocalsInit]
sealed class ArcaneFont(ModuleBase module) : Components.Adds(module, (uint)OID.ArcaneFont, forbidDots: true)
{
    // Not BMR, which leaves every font at 0 for whoever is outside the jail. At 0 the fonts stood level with the bosses
    // and were never named to the rotation (one toon of three looked at a font in 10s, 2026-11-28 15:47); at 1 for
    // all, each toon took a different font of its own choosing and five fonts of 427k lost 300k between them in the
    // 12s before the tank died (16:17). The jail opens when all five are dead, and the community way splits them:
    // the damage dealers take the east pair and the west pair, the healer the south one. So a toon's own font is 1,
    // the nearer of its pair to Grief first, and the rest stay at 0 until its own are dead.
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var jailed = actor.FindStatus((uint)SID.HellishEarth) != null;
        var fonts = Module.Enemies((uint)OID.ArcaneFont);
        var side = HellishEarthJail.Side(Raid, actor);
        Actor? own = null;
        for (var i = 0; i < fonts.Count; ++i)
        {
            var f = fonts[i];
            if (f.IsDead || !f.IsTargetable || HellishEarthJail.SideOf(Module.Center, f.Position) != side)
                continue;
            if (own == null || f.Position.Z < own.Position.Z)
                own = f;
        }
        for (var i = 0; i < fonts.Count; ++i)
        {
            if (hints.FindEnemy(fonts[i]) is AIHints.Enemy e)
            {
                e.Priority = jailed ? AIHints.Enemy.PriorityInvincible : own == null || fonts[i] == own ? 1 : 0;
                e.ForbidDOTs = true;
            }
        }
    }
}

[SkipLocalsInit]
sealed class HellishEarthPull(ModuleBase module) : Components.GenericKnockback(module)
{
    private Actor? _caster;
    private Actor? _target;
    private readonly Knockback[] _kb = new Knockback[1];

    public override ReadOnlySpan<Knockback> ActiveKnockbacks(int slot, Actor actor)
    {
        if (_caster?.CastInfo is not ActorCastInfo cast)
            return [];
        var distance = actor == _target ? 60f : 10f;
        _kb[0] = new(_caster.Position, distance, Module.CastFinishAt(cast), kind: Kind.TowardsOrigin, ignoreImmunes: true);
        return _kb;
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (actor == _target)
        {
            if (actor.Role != Role.Tank)
                hints.Add("Too far from boss!");
        }
        else if (_target != null && actor.Role == Role.Tank)
        {
            hints.Add("Go far to bait tether!");
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.HellishEarth2)
            _caster = caster;
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.HellishEarth1 or (uint)AID.HellishEarth2)
        {
            _target = null;
            _caster = null;
            ++NumCasts;
        }
    }

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        if (tether.ID == (uint)TetherID.HellishEarth)
            _target = World.Actors.Find(tether.Target);
    }
}

// Not BMR, which draws the pull and tells the tank "go far to bait tether".
// Hellish Earth (two pulls, 2026-11-28 15:38 and 15:45, Quantum 15). Grief tethers whoever stands farthest from it
// (the tether changed hands five times in two casts, each time to the toon then farthest), and when the 5.7s cast
// ends that toon is pulled to (-600,-308) and jailed there; the rest are pulled 10y toward it (15.0 to 5.2). The
// jail is a circle of about 6y: a toon inside holds status 4566 (held at 5.7y, not at 7.5y), and
// a toon that leaves again is hit by Hellish Torment for 9,999,999. Xia fled an Eruption into it and out (1.7s
// inside, dead), Saar grazed it (1.35s, dead); in the other pull the tether ended on the healer, who walked out
// after 2.9s, and Hellish Torment's second half then killed all four. With the jailed toon dead the same raidwide
// follows. So: the tank takes the tether from a back corner, everyone else stands nearer Grief and far enough from
// the middle that the pull leaves them outside; once it has formed, whoever is inside stays inside and everyone else
// keeps out.
[SkipLocalsInit]
sealed class HellishEarthJail(ModuleBase module) : ModuleComponent(module)
{
    private const float JailYalms = 6f;
    private const float KeepOutYalms = 7.5f;   // 6 measured, and a toon stood at 7.5 for three seconds unharmed
    private const float StayInYalms = 5.2f;    // the status was still held at 5.7
    private const float TailStayInYalms = 5.8f; // for the two seconds of the tail, which leaves 4.5 to the edge free
    private const float TailWideYalms = 5f;    // the tail's line is 4.5 either side; the jailed toon keeps 0.5 more

    // Where each stands while the tether is decided, from the floor's middle: the tank in a back corner, 46y from
    // Grief; the healer straight south, 41.5y, the next farthest; the damage dealers east and west. Every spot but
    // the tank's is 18.5y or more from the jail's middle: the pull is 10y (BMR's figure; Saar went from 15.0y to 5.2y
    // at 17:15 on 2026-11-28, was jailed beside the tank for 52s and never reached a font; the first spots were set
    // for a pull of 7.5, read off two toons who had walked back out).
    private static readonly WDir BaitSpot = new(-17.5f, 12.5f), SouthSpot = new(0f, 11.5f), EastSpot = new(17f, 2f), WestSpot = new(-17f, 2f);

    private WPos _middle;
    private DateTime _pull, _formedAt;
    private bool _casting, _formed;
    private (WPos Origin, Angle Rotation, DateTime At)? _tail;

    /// <summary>Which fonts are a toon's: 0 the east pair, 1 the west pair, 2 the south one, -1 none (a tank). Damage
    /// dealers alternate east and west, melee first, then by id.</summary>
    public static int Side(PartyState raid, Actor actor)
    {
        if (actor.Role == Role.Tank)
            return -1;
        if (actor.Role == Role.Healer)
            return 2;
        var before = 0;
        var party = raid.WithoutSlot(true, true, true);
        for (var i = 0; i < party.Length; ++i)
        {
            var p = party[i];
            if (p == actor || p.Role is Role.Tank or Role.Healer)
                continue;
            if (p.Role == Role.Melee && actor.Role != Role.Melee || p.Role == actor.Role && p.InstanceID < actor.InstanceID)
                ++before;
        }
        return before & 1;
    }

    /// <summary>The side a font stands on, as <see cref="Side"/> numbers them.</summary>
    public static int SideOf(WPos center, WPos font) => font.X > center.X + 3f ? 0 : font.X < center.X - 3f ? 1 : 2;

    /// <summary>The cast is running: the tether is being decided.</summary>
    public bool Casting => _casting;

    private Actor? Tank()
    {
        Actor? tank = null;
        var party = Raid.WithoutSlot();
        for (var i = 0; i < party.Length; ++i)
            if (party[i].Role == Role.Tank && !party[i].IsDead && (tank == null || party[i].InstanceID < tank.InstanceID))
                tank = party[i];
        return tank;
    }

    private bool Inside(Actor actor)
        => actor.FindStatus((uint)SID.HellishEarth) != null && (actor.Position - _middle).LengthSq() < (JailYalms + 0.5f) * (JailYalms + 0.5f);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.ManifoldLashingsEnd)
            _tail = (spell.LocXZ != default ? spell.LocXZ : caster.Position, spell.Rotation, Module.CastFinishAt(spell));
        if (spell.Action.ID != (uint)AID.HellishEarth2)
            return;
        _middle = spell.LocXZ != default ? spell.LocXZ : caster.Position;
        _pull = Module.CastFinishAt(spell);
        _casting = true;
        _formed = false;
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.ManifoldLashingsEnd)
            _tail = null;
        if (spell.Action.ID is (uint)AID.HellishEarth1 or (uint)AID.HellishEarth2 && _casting)
        {
            _casting = false;
            _formed = true;
            _formedAt = World.CurrentTime;
        }
    }

    public override void OnActorDestroyed(Actor actor)
    {
        if (actor.OID == (uint)OID.HellishEarth)
            _formed = false;
    }

    public override void Update()
    {
        // the zone going is the end; so is nobody being in it, a few seconds after it formed
        if (!_formed || (World.CurrentTime - _formedAt).TotalSeconds < 3d)
            return;
        var party = Raid.WithoutSlot();
        for (var i = 0; i < party.Length; ++i)
            if (party[i].FindStatus((uint)SID.HellishEarth) != null)
                return;
        _formed = false;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_casting)
        {
            // with no tank alive the first damage dealer takes the tether, not the healer
            var baiter = Tank();
            if (baiter == null && Side(Raid, actor) == 0)
                baiter = actor;
            var spot = actor == baiter ? BaitSpot : Side(Raid, actor) switch { 0 => EastSpot, 1 => WestSpot, _ => SouthSpot };
            hints.AddForbiddenZone(new SDInvertedCircle(Module.Center + spot, 1.5f), _pull);
        }
        else if (_formed)
        {
            if (Inside(actor))
            {
                // the tail crosses the jail and leaves a sliver either side: the line alone was cleared by 0.03y
                hints.TemporaryObstacles.Add(new SDInvertedCircle(_middle, _tail != null ? TailStayInYalms : StayInYalms));
                if (_tail is { } tail)
                    hints.AddForbiddenZone(new SDRect(tail.Origin, tail.Rotation, 42f, 0f, TailWideYalms), tail.At);
            }
            else
                hints.AddForbiddenZone(new SDCircle(_middle, KeepOutYalms), default);
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (_formed)
            Arena.ZoneCircleOutline(_middle, JailYalms, Inside(pc) ? Colors.Safe : Colors.Danger);
    }
}

[SkipLocalsInit]
sealed class ManifoldLashingsTower(ModuleBase module) : Components.GenericTowers(module)
{
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        // Not BMR, which keeps the tower until the tail has landed. The tail is a line through the tower, cast when the
        // third lash is over: held in the tower the tank found "no safe spot", stood, and died to it (143,750 on
        // 130,324; 2026-11-28 16:17).
        if (spell.Action.ID == (uint)AID.ManifoldLashingsEnd)
            Towers.Clear();
        if (spell.Action.ID != (uint)AID.ManifoldLashingsFirst)
            return;
        BitMask nonTanks = default;
        var party = Raid.WithSlot();
        for (var i = 0; i < party.Length; ++i)
        {
            var (slot, p) = party[i];
            if (p.Role != Role.Tank)
                nonTanks.Set(slot);
        }
        Towers.Add(new(caster.Position, 2f, forbiddenSoakers: nonTanks, activation: Module.CastFinishAt(spell)));
    }

    // Not BMR: the base only keeps the others out, nobody is sent in (Gigantis lost 30 of 87 towers that way).
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (Towers.Count == 0)
            return;
        if (!Towers[0].ForbiddenSoakers[slot])
            hints.AddForbiddenZone(new SDInvertedCircle(Towers[0].Position, 2f), Towers[0].Activation);
        // Three lashes in 1.4s on whoever soaks (58-76k each at Quantum 15): a tankbuster, announced from the cast's
        // start so the rotation has its mitigation up. The invulnerability went to Spinelash 36s before.
        BitMask soakers = default;
        var party = Raid.WithSlot();
        for (var i = 0; i < party.Length; ++i)
            if (!Towers[0].ForbiddenSoakers[party[i].slot])
                soakers.Set(party[i].slot);
        hints.AddPredictedDamage(soakers, Towers[0].Activation, AIHints.PredictedDamageType.Tankbuster, (uint)AID.ManifoldLashingsFirst);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.ManifoldLashingsFirst:
            case (uint)AID.ManifoldLashingsRest:
                ++NumCasts;
                break;
            case (uint)AID.ManifoldLashingsEnd:
                Towers.Clear();
                break;
        }
    }
}

[SkipLocalsInit]
sealed class Flameborn(ModuleBase module) : Components.Adds(module, (uint)OID.Flameborn)
{
    private readonly Dictionary<Actor, Actor> _tethers = [];

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        if (source.OID == (uint)OID.Flameborn && World.Actors.Find(tether.Target) is Actor target)
            _tethers[source] = target;
    }

    public override void OnUntethered(Actor source, in ActorTetherInfo tether) => _tethers.Remove(source);

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var adds = Module.Enemies((uint)OID.Flameborn);
        for (var i = 0; i < adds.Count; ++i)
        {
            var add = adds[i];
            if (hints.FindEnemy(add) is AIHints.Enemy e)
            {
                e.Priority = _tethers.ContainsKey(add) ? -1 : AIHints.Enemy.PriorityPointless;
                e.ForbidDOTs = true;
            }
        }
    }

    public override void DrawArenaBackground(int pcSlot, Actor pc)
    {
        foreach (var (a, b) in _tethers)
            Arena.AddLine(a.Position, b.Position, Colors.Danger);
    }
}

[SkipLocalsInit]
sealed class FlamebornAura(ModuleBase module) : Components.GenericAOEs(module)
{
    private readonly List<Actor> _adds = [];
    private readonly List<AOEInstance> _aoes = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        _aoes.Clear();
        for (var i = 0; i < _adds.Count; ++i)
        {
            var a = _adds[i];
            _aoes.Add(new(new AOEShapeCircle(4f * (a.HitboxRadius / 2.6f)), a.Position));
        }
        return CollectionsMarshal.AsSpan(_aoes);
    }

    public override void OnActorTargetable(Actor actor)
    {
        if (actor.OID == (uint)OID.Flameborn)
            _adds.Add(actor);
    }

    public override void OnActorUntargetable(Actor actor) => _adds.Remove(actor);
}

[SkipLocalsInit]
sealed class CrimeAndPunishmentHint(ModuleBase module) : Components.CastHint(module, (uint)AID.CrimeAndPunishmentVisual, "Get the dark debuff before the rot lands!");

// BMR has the text hint, the circle and who is immune. The rest is NOT BMR and has NO recording behind it (no pull had
// reached Crime and Punishment by 2026-11-28): it is built from Fae Fiyaa's Crime and Punishment deck and the two
// Hibiya615 presets, and every number in it is theirs or a guess.
// What they say: one random toon gets Sin Bearer (4567), which gains stacks, faster under Light Vengeance; at 16 it
// bursts in 4y round the holder as a two-toon stack and passes to who it hits, who also gets a 3s Doom to Esuna;
// a toon that has held it cannot hold it again (Without Sin, 4569). Everyone takes dark when the cast begins. The
// first pass is forced early, the holder stepping into a light pool at 8-10 stacks; the later ones "resolve
// naturally": first to the melee or ranged partner, then to the role partner, then to the partner again, which
// walks it through all four. The last holder keeps dark through both Drain Aethers and loses it there.
// So: the holder is dark and so is everyone who has not held it; who has held it is light. From 8 stacks the one it
// goes to next stands with the holder and the others keep away, unless another mechanic has its own places. For the
// first pass the holder takes light once its partner is beside it, and the partner keeps out of the light pools.
[SkipLocalsInit]
sealed class SinBearer(ModuleBase module) : ModuleComponent(module)
{
    private const int ComeStacks = 8;
    private const float PartnerYalms = 2.5f;  // the burst is 4
    private const float BesideYalms = 3.5f;   // near enough for the holder to go for its light pool
    private const float ClearYalms = 6f;
    private const double CastSeconds = 10d;   // the cast is 6.7s; after this the "everyone dark" stands down by itself

    private Actor? _bearer;
    private int _stacks;
    private BitMask _immune;
    private DateTime _castUntil;

    /// <summary>Who holds it now.</summary>
    public Actor? Bearer => _bearer;

    private int Stacks => _bearer?.FindStatus((uint)SID.SinBearer) is ActorStatus s ? s.Extra : 0;

    // tank and the first damage dealer are one pair, healer and the second the other (the fonts' sides)
    private int Pair(Actor a) => a.Role == Role.Tank ? 0 : a.Role == Role.Healer ? 1 : HellishEarthJail.Side(Raid, a);

    private static bool Support(Actor a) => a.Role is Role.Tank or Role.Healer;

    /// <summary>Who it goes to next: the holder's partner, then its role partner, then anyone who has not held it.</summary>
    private Actor? Receiver()
    {
        if (_bearer == null)
            return null;
        Actor? partner = null, role = null, any = null;
        var party = Raid.WithSlot();
        for (var i = 0; i < party.Length; ++i)
        {
            var (slot, p) = party[i];
            if (p == _bearer || p.IsDead || _immune[slot])
                continue;
            if (Pair(p) == Pair(_bearer))
                partner ??= p;
            else if (Support(p) == Support(_bearer))
                role ??= p;
            else
                any ??= p;
        }
        return partner ?? role ?? any;
    }

    // the first pass, brought forward: nobody has held it yet, the stacks are up and the partner is beside the holder
    private bool Forcing(Actor? receiver)
        => _bearer != null && receiver != null && _immune.None() && Stacks >= ComeStacks
            && (receiver.Position - _bearer.Position).LengthSq() < BesideYalms * BesideYalms;

    /// <summary>The Vengeance a toon should hold while this runs: true light, false dark, null no say.</summary>
    public bool? Colour(int slot, Actor actor)
    {
        if (World.CurrentTime < _castUntil)
            return false;
        if (_bearer == null)
            return null;
        // once it has taken light for the first pass it keeps it: sent back to dark when the partner fell a step
        // behind, it would walk between the pools
        if (actor == _bearer)
            return Forcing(Receiver()) || _immune.None() && Stacks >= ComeStacks && Module.FindComponent<LightAndDark>() is { } pools && pools.HoldsLight(slot);
        return _immune[slot];
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.CrimeAndPunishmentVisual)
            _castUntil = World.FutureTime(CastSeconds);
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        switch (status.ID)
        {
            case (uint)SID.SinBearer:
                _bearer = actor;
                _stacks = status.Extra;
                _castUntil = default;
                break;
            case (uint)SID.WithoutSin:
                _immune.Set(Raid.FindSlot(actor.InstanceID));
                break;
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.SinBearer && actor == _bearer)
            _bearer = null;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_bearer == null || Stacks < ComeStacks || Module.FindComponent<LightAndDark>() is not { } pools || pools.PlacesTaken || pools.MustRefresh(slot))
            return;
        // a toon still on its way to the colour it should hold goes there first: the pool and the partner are two
        // places, and asked for both it stands still (the holder's own change to light is the pass itself)
        if (actor != _bearer && Colour(slot, actor) is { } wanted && wanted != pools.HoldsLight(slot))
            return;
        var receiver = Receiver();
        var forcing = Forcing(receiver);
        // the two come together where the holder is, but a tank is not walked off the boss: then the holder goes to it
        // (not for the first pass, where the holder has a pool to reach and the partner follows)
        var holderWalks = receiver is { Role: Role.Tank } && _immune.Any();
        if (actor == _bearer)
        {
            if (holderWalks)
                hints.AddForbiddenZone(new SDInvertedCircle(receiver!.Position, PartnerYalms), default);
        }
        else if (actor == receiver)
        {
            if (!holderWalks)
                hints.AddForbiddenZone(new SDInvertedCircle(_bearer.Position, PartnerYalms), default);
            if (forcing || _immune.None())
                pools.KeepOffLight(actor, hints);
        }
        else
            hints.AddForbiddenZone(new SDCircle(_bearer.Position, ClearYalms), default);
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (actor == _bearer && _stacks >= 10)
            hints.Add("Pass the debuff to someone without it!");
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (_bearer != null && !_immune[pcSlot])
            Arena.ZoneCircleOutline(_bearer.Position, 4f, _bearer == pc ? Colors.Safe : Colors.Danger);
    }

    public override PlayerPriority CalcPriority(int pcSlot, Actor pc, int playerSlot, Actor player, ref uint customColor)
        => player == _bearer ? PlayerPriority.Interesting : PlayerPriority.Irrelevant;
}

[SkipLocalsInit]
sealed class Doom(ModuleBase module) : ModuleComponent(module)
{
    private Actor? _victim;

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.Doom)
            _victim = actor;
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.Doom && _victim == actor)
            _victim = null;
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (_victim is Actor t && t.PendingDispels.Count == 0 && actor.Class.CanEsuna())
            hints.Add($"Cleanse {t.Name}!");
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_victim != null && Raid.FindSlot(_victim.InstanceID) is var v && v >= 0)
            hints.ShouldCleanse.Set(v);
    }

    public override PlayerPriority CalcPriority(int pcSlot, Actor pc, int playerSlot, Actor player, ref uint customColor)
        => pc.Class.CanEsuna() && player == _victim ? PlayerPriority.Critical : PlayerPriority.Irrelevant;
}
