// Heaven-on-High trash: the casts the cast-bar guess gets wrong or leaves out, from BossmodReborn's HoHFloorModule, the
// sheet and the wiki (none seen in a recording). Jaws and Shuck hit one player, who gets out of range or behind a wall.
// Five gazes are not named like gazes. The Dragon's Voice is a ring the sheet calls a 30y circle, and Blanket Thunder a
// 30y circle that can be left. Three cones have no angle on the sheet (120 degrees in a Splatoon preset).
// Not covered: interrupts and stuns; any hit the shark's dash makes with no cast bar.
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.DeepDungeon.HeavenOnHigh.Trash;

public enum AID : uint
{
    Jaws = 11981, // Heavenly Shark->player, 3.5s cast, single-target, range 25
    Shuck = 11982, // Heavenly Amikiri->player, 4.0s cast, single-target, range 25
    BlanketThunder = 11984, // Heavenly Yumemi->self, 4.0s cast, range 30 circle
    BlindingBurst = 12174, // ->self, 3.0s cast, range 25 circle, gaze
    NightmarishLight = 12322, // ->self, 4.0s cast, range 30+R circle, gaze
    ShiftingLight = 12357, // ->self, 3.0s cast, range 30+R circle, gaze
    Cry = 12350, // ->self, 5.0s cast, range 12+R circle
    AtropineSpore = 12415, // ->self, 4.0s cast, range 9.5-41 donut
    FrondFatale = 12416, // ->self, 3.0s cast, range 40 circle, gaze
    TheDragonsVoice = 12432, // ->self, 4.5s cast, range 8-30 donut
    Hex = 12442, // ->self, 4.0s cast, range 30 circle, gaze
    HorrisonousBlast = 12258, // ->self, 4.0s cast, range 16+R circle
    TenkaGoken = 12103, // Heavenly Hatamoto (24-27): 120-degree cone by Splatoon
    CalcifyingMist = 12397, // Heavenly Naga (51-54): the same, and looked away from
    RipperClaw = 12508, // Heavenly Rakshasa (86-89): the same
}

public abstract class HoHTrash : ZoneModule
{
    /// <summary>How far each gaze reaches in yalms, from BossmodReborn.</summary>
    private static readonly Dictionary<uint, float> Gazes = new()
    {
        [(uint)AID.BlindingBurst] = 25f,
        [(uint)AID.NightmarishLight] = 35f,
        [(uint)AID.ShiftingLight] = 35f,
        [(uint)AID.FrondFatale] = 40f,
        [(uint)AID.Hex] = 30f,
    };

    /// <summary>Hits on one player that miss out of range (the sheet's range past both hitboxes) or behind a wall.</summary>
    private static readonly IReadOnlyDictionary<uint, SightCasts.Entry> OutOfReach = new Dictionary<uint, SightCasts.Entry>
    {
        [(uint)AID.Jaws] = new(25f, OnTarget: true),
        [(uint)AID.Shuck] = new(25f, OnTarget: true),
    };

    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.BlanketThunder] = new(_ => new AOEShapeCircle(30f)),
        [(uint)AID.Cry] = new(a => new AOEShapeCircle(12f + a.HitboxRadius)),
        [(uint)AID.HorrisonousBlast] = new(a => new AOEShapeCircle(16f + a.HitboxRadius)),
        [(uint)AID.AtropineSpore] = new(_ => new AOEShapeDonut(9.5f, 41f)),
        [(uint)AID.TheDragonsVoice] = new(_ => new AOEShapeDonut(7.5f, 38f)),
        [(uint)AID.TenkaGoken] = new(a => new AOEShapeCone(8f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.CalcifyingMist] = new(a => new AOEShapeCone(6f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.RipperClaw] = new(a => new AOEShapeCone(5f + a.HitboxRadius, 60f.Degrees())),
    };

    private readonly record struct Cast(ulong Caster, ulong Target, uint Action, DateTime Lands);

    private readonly CastCorrections casts;
    private readonly SightCasts sight;
    private readonly List<Cast> watched = [];
    private readonly EventSubscriptions subscriptions;

    protected HoHTrash(WorldState ws) : base(ws)
    {
        this.casts = new CastCorrections(ws, Table);
        this.sight = new SightCasts(ws, OutOfReach);
        this.subscriptions = new(
            ws.Actors.CastStarted.Subscribe(actor =>
            {
                if (actor.CastInfo is { } cast && Gazes.ContainsKey(cast.Action.ID))
                {
                    this.watched.RemoveAll(c => c.Caster == actor.InstanceID);
                    this.watched.Add(new Cast(actor.InstanceID, cast.TargetID, cast.Action.ID, ws.FutureTime(cast.RemainingTime)));
                }
            }),
            ws.Actors.CastFinished.Subscribe((actor, _) => this.watched.RemoveAll(c => c.Caster == actor.InstanceID)),
            ws.Actors.Removed.Subscribe(actor => this.watched.RemoveAll(c => c.Caster == actor.InstanceID)));
    }

    protected override void Dispose(bool disposing)
    {
        this.casts.Dispose();
        this.sight.Dispose();
        this.subscriptions.Dispose();
        base.Dispose(disposing);
    }

    // Blinding Burst is the one gaze the guess draws (a 25y circle): leaving it means running 25 yalms instead of turning
    public override bool ReplacesGuess(uint action) => this.casts.Replaces(action) || action == (uint)AID.BlindingBurst;

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        this.casts.AddForbiddenZones(hints);
        this.sight.AddForbiddenZones(player, hints);
        foreach (var c in this.watched)
        {
            if (World.Actors.Find(c.Caster) is not { IsDeadOrDestroyed: false } caster)
                continue;
            if (Gazes.TryGetValue(c.Action, out var reach))
            {
                var toCaster = caster.Position - player.Position;
                if (toCaster.LengthSq() <= reach * reach && toCaster.LengthSq() > 0.01f)
                    hints.ForbiddenDirections.Add((Angle.FromDirection(toCaster), 45f.Degrees(), c.Lands));
            }
        }
    }
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 540)]
public sealed class HoH10Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 541)]
public sealed class HoH20Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 542)]
public sealed class HoH30Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 543)]
public sealed class HoH40Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 544)]
public sealed class HoH50Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 545)]
public sealed class HoH60Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 546)]
public sealed class HoH70Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 547)]
public sealed class HoH80Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 548)]
public sealed class HoH90Trash(WorldState ws) : HoHTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 549)]
public sealed class HoH100Trash(WorldState ws) : HoHTrash(ws);
