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
sealed class ScourgingBlaze(ModuleBase module) : Components.Exaflare(module, 5f)
{
    private readonly List<(WDir, WPos)> crystals = [];
    private WDir next;
    public readonly Endwalker.DeepDungeon.PilgrimsTraverse.ExaflareLanes Lanes = new();
    public int Direction;
    private AOEShapeCustom? shape;
    public bool Show;

    // The base builds the list on demand. BMR returns its base's cached field here; the port returned Minerva's
    // optional override list, which nothing fills, so these exaflares were never drawn or dodged (found 2026-11-26).
    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => Show ? base.ActiveAOEs(slot, actor) : [];

    public void ShowAOEs()
    {
        Show = true;
        shape = null;
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID is (uint)AID.ScourgingBlazeFirst or (uint)AID.ScourgingBlazeLowFirst)
        {
            var count = crystals.Count;
            var pos = caster.Position;
            var crys = CollectionsMarshal.AsSpan(crystals);

            for (var i = 0; i < count; ++i)
            {
                ref var c = ref crys[i];
                var loc = c.Item2;
                if (loc.AlmostEqual(pos, 1f))
                {
                    var dir = c.Item1;
                    var offset = loc - Center;
                    var intersect = (int)Intersect.RayAABB(offset, dir, 18.1f, 14.1f);
                    var maxexplosions = intersect / 4 + 1;
                    var act = Module.CastFinishAt(spell);
                    Lines.Add(new(loc, 4f * dir, act, 1d, maxexplosions, maxexplosions, rotation: dir.ToAngle()));
                    intersect = (int)Intersect.RayAABB(offset, -dir, 18.1f, 14.1f);
                    maxexplosions = intersect / 4 + 1;
                    Lines.Add(new(loc, -4f * dir, act, 1d, maxexplosions, maxexplosions, rotation: (-dir).ToAngle()));
                    Lanes.Started(act);
                    if (Lines.Count >= 2 * crystals.Count) // every crystal has cast: twelve at Quantum 40, eight at 15
                    {
                        crystals.Clear();
                    }
                    return;
                }
            }
        }
    }

    public override void OnActorCreated(Actor actor)
    {
        if (actor.OID == (uint)OID.Crystal)
        {
            crystals.Add((next, actor.Position));
            // BMR waits for twelve, Quantum 40's count. At Quantum 15 there are eight, the component never armed and
            // the whole party died to exaflares nothing drew (two pulls, 2026-11-28 15:25 and 15:27). At 40 this runs
            // at eight and again, for good, at twelve.
            if (crystals.Count is 8 or 12)
            {
                var rects = new Rectangle[crystals.Count];
                for (var i = 0; i < rects.Length; ++i)
                {
                    var c = crystals[i];
                    rects[i] = new(c.Item2, 5f, 40f, c.Item1.ToAngle());
                }
                shape = new(Center, [new Rectangle(Q1FinalVerse.ArenaCenter, 20f, 15f)], rects);
                Lanes.Set(crystals, Center);
            }
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        // The spot stands unless this toon's buff is about to run out, or something else lands on the spot: a Ball of
        // Fire baited there killed Korha standing on it (2026-11-26 22:54). Then the single blasts are dodged instead.
        if (Lanes.Up(World.CurrentTime) && !Lanes.SpotTaken(hints, World.CurrentTime) && !(Module.FindComponent<LightAndDark>() is { } pools && pools.MustRefresh(slot)))
            Lanes.AddHints(hints);
        else
            base.AddAIHints(slot, actor, assignment, hints);
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (shape == null)
        {
            return;
        }

        shape.Outline(Arena, Center, default, Colors.Safe, 2f);
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.ScourgingBlazeVisualWE1:
            case (uint)AID.ScourgingBlazeVisualWE2:
            case (uint)AID.ScourgingBlazeLowVisualWE1:
            case (uint)AID.ScourgingBlazeLowVisualWE2:
                next = new(1f, default);
                ++Direction;
                break;
            case (uint)AID.ScourgingBlazeVisualNS1:
            case (uint)AID.ScourgingBlazeVisualNS2:
            case (uint)AID.ScourgingBlazeLowVisualNS1:
            case (uint)AID.ScourgingBlazeLowVisualNS2:
                next = new(default, 1f);
                ++Direction;
                break;
            case (uint)AID.ScourgingBlazeFirst:
            case (uint)AID.ScourgingBlazeLowFirst:
                var pos = caster.Position;
                ++NumCasts;
                var count = Lines.Count - 1;
                for (var i = count; i >= 0; --i)
                {
                    var line = Lines[i];
                    if (line.Next.AlmostEqual(pos, 0.1f) && (World.CurrentTime - line.NextExplosion).TotalSeconds < 1d)
                    {
                        AdvanceLine(line, pos);
                        if (line.ExplosionsLeft == 0)
                        {
                            Lines.RemoveAt(i);
                        }
                    }
                }
                break;
            case (uint)AID.ScourgingBlazeRest:
            case (uint)AID.ScourgingBlazeLowRest:
                var pos2 = spell.TargetXZ;

                var count2 = Lines.Count;
                for (var i = 0; i < count2; ++i)
                {
                    var line = Lines[i];
                    if (line.Next.AlmostEqual(pos2, 0.1f) && caster.Rotation.AlmostEqual(line.Rotation, Angle.DegToRad))
                    {
                        AdvanceLine(line, pos2);
                        if (line.ExplosionsLeft == 0)
                        {
                            Lines.RemoveAt(i);
                        }
                        return;
                    }
                }
                break;
        }
    }
}
