// Eureka Orthos trash: the casts a wall stops, and shapes the cast-bar guess draws too small or drops.
// The sheet has no angle for three gaze cones and no hole for the rings: drawn at Nagumo's Splatoon presets' sizes.
// Long casts over a circle too wide to walk out of are drawn less the ground a wall hides from the caster.
// Allagan Fear is a gaze not named like one; Electric Whorl is a ring, its hole drawn at 6y, not BossmodReborn's 8y.
// Not covered: interrupts and stuns, Gelid Charge's and Smoldering Scales' spikes, second hits with no cast bar,
// the 93-98 chimera's breaths, the 86-89 Sweeps, Beastly Roar and Unholy. Nothing here was seen in a recording.
using System;
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Endwalker.DeepDungeon.EurekaOrthos.Trash;

public enum AID : uint
{
    EclipticMeteor = 33043, // floors 1-9: 12s cast, 50y
    SelfDetonate = 32410, // 21-29: 10s cast, 40y
    Explosion = 32452, // 41-49: 7s cast, 60y
    Quake = 32470, // 41-49: 5s cast, 30y, can be interrupted
    AbyssalCry = 32467, // 41-49: 6s cast, 30y
    AquaSpear = 32500, // 5.5s cast, a charge 5y wide; BossmodReborn hides from it within 50y
    WindsOfWinter1 = 32785, // 71-79: 40y; a wall or a stun, by the presets
    WindsOfWinter2 = 33194,
    RipeBanana = 33195, // 76-79: a 2s buff, then Chest Thump
    ChestThump = 32680, // 2s cast, 50y
    HighVoltage = 32878, // 91-98: 7.5s cast, 30y, can be interrupted
    Genesis1 = 32708, // one of the three special mobs: 80y
    Genesis2 = 32709,
    Genesis3 = 32710,
    ColdGaze = 32427, // 21-29: 100-degree cone by Splatoon
    CursedGaze = 32448, // 31-39: 120
    StoneGaze = 32967, // 61-69: 120
    TheDragonsVoice = 32444, // 31-39: a 7-37 ring by Splatoon, 8-30 by BossmodReborn
    TheDragonsVoice2 = 32910, // 93-98: 6-31
    RingingBurst = 32775, // 86-89: 6-30
    AllaganFear = 32896, // 91-98 Orthos Fitter->self, range 30 circle, gaze
    ElectricWhorl = 33186, // ->self, 4.0s cast, range 60 circle by the sheet, a ring
    Catharsis = 32732, // ->self, 10.0s cast, range 40 circle
    RingCannon = 32876, // 91-98: hole 7.5; the sheet's edge is 40
}

public abstract class EOTrash : ZoneModule
{
    private static readonly IReadOnlyDictionary<uint, SightCasts.Entry> BehindWalls = new Dictionary<uint, SightCasts.Entry>
    {
        [(uint)AID.EclipticMeteor] = new(50f),
        [(uint)AID.SelfDetonate] = new(40f),
        [(uint)AID.Explosion] = new(60f),
        [(uint)AID.Quake] = new(30f),
        [(uint)AID.AbyssalCry] = new(30f),
        [(uint)AID.AquaSpear] = new(50f),
        [(uint)AID.WindsOfWinter1] = new(40f),
        [(uint)AID.WindsOfWinter2] = new(40f),
        // Chest Thump's own cast is two seconds: the banana before it is the time to go
        [(uint)AID.RipeBanana] = new(50f),
        [(uint)AID.ChestThump] = new(50f),
        [(uint)AID.HighVoltage] = new(30f),
        [(uint)AID.Genesis1] = new(80f),
        [(uint)AID.Genesis2] = new(80f),
        [(uint)AID.Genesis3] = new(80f),
    };

    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.ColdGaze] = new(a => new AOEShapeCone(12f + a.HitboxRadius, 50f.Degrees())),
        [(uint)AID.CursedGaze] = new(a => new AOEShapeCone(8f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.StoneGaze] = new(a => new AOEShapeCone(10f + a.HitboxRadius, 60f.Degrees())),
        [(uint)AID.TheDragonsVoice] = new(_ => new AOEShapeDonut(7f, 37f)),
        [(uint)AID.TheDragonsVoice2] = new(_ => new AOEShapeDonut(6f, 31f)),
        [(uint)AID.RingingBurst] = new(_ => new AOEShapeDonut(6f, 30f)),
        [(uint)AID.RingCannon] = new(_ => new AOEShapeDonut(7.5f, 40f)),
        [(uint)AID.ElectricWhorl] = new(_ => new AOEShapeDonut(6f, 60f)),
        [(uint)AID.Catharsis] = new(_ => new AOEShapeCircle(40f)),
    };

    /// <summary>How far each gaze reaches past the caster's edge: inside it, looking at the caster when it lands is the hit.</summary>
    private static readonly Dictionary<uint, float> Gazes = new()
    {
        [(uint)AID.AllaganFear] = 30f,
    };

    private readonly record struct GazeCast(ulong Caster, uint Action, DateTime Lands);

    private readonly SightCasts sight;
    private readonly CastCorrections casts;
    private readonly List<GazeCast> watched = [];
    private readonly EventSubscriptions subscriptions;

    protected EOTrash(WorldState ws) : base(ws)
    {
        this.sight = new SightCasts(ws, BehindWalls);
        this.casts = new CastCorrections(ws, Table);
        this.subscriptions = new(
            ws.Actors.CastStarted.Subscribe(actor =>
            {
                if (actor.CastInfo is { } cast && Gazes.ContainsKey(cast.Action.ID))
                {
                    this.watched.RemoveAll(c => c.Caster == actor.InstanceID);
                    this.watched.Add(new GazeCast(actor.InstanceID, cast.Action.ID, ws.FutureTime(cast.RemainingTime)));
                }
            }),
            ws.Actors.CastFinished.Subscribe((actor, _) => this.watched.RemoveAll(c => c.Caster == actor.InstanceID)),
            ws.Actors.Removed.Subscribe(actor => this.watched.RemoveAll(c => c.Caster == actor.InstanceID)));
    }

    protected override void Dispose(bool disposing)
    {
        this.sight.Dispose();
        this.casts.Dispose();
        this.subscriptions.Dispose();
        base.Dispose(disposing);
    }

    public override bool ReplacesGuess(uint action) => this.sight.Replaces(action) || this.casts.Replaces(action) || Gazes.ContainsKey(action);

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints)
    {
        this.sight.AddForbiddenZones(player, hints);
        this.casts.AddForbiddenZones(hints);
        foreach (var c in this.watched)
        {
            if (World.Actors.Find(c.Caster) is not { IsDeadOrDestroyed: false } caster)
                continue;
            var reach = Gazes[c.Action] + caster.HitboxRadius;
            var toCaster = caster.Position - player.Position;
            if (toCaster.LengthSq() <= reach * reach && toCaster.LengthSq() > 0.01f)
                hints.ForbiddenDirections.Add((Angle.FromDirection(toCaster), 45f.Degrees(), c.Lands));
        }
    }
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 897)]
public sealed class EO10Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 898)]
public sealed class EO20Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 899)]
public sealed class EO30Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 900)]
public sealed class EO40Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 901)]
public sealed class EO50Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 902)]
public sealed class EO60Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 903)]
public sealed class EO70Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 904)]
public sealed class EO80Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 905)]
public sealed class EO90Trash(WorldState ws) : EOTrash(ws);
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 906)]
public sealed class EO100Trash(WorldState ws) : EOTrash(ws);
