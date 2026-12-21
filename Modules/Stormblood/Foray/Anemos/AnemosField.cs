// Eureka Anemos: the casts the cast-bar guess gets wrong. BossmodReborn has no Anemos fights.
// The Void Garm's Dragon's Voice is a ring the sheet calls a 30y circle; its hole measured between 6.9y and 8.5y.
using System.Collections.Generic;
using Minerva;
using Minerva.Automation;

namespace Minerva.Stormblood.Foray.Anemos;

public enum AID : uint
{
    TheDragonsVoice = 10965, // Void Garm->self, 5.0s cast, range 8-30 donut
}

[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 283)]
public sealed class AnemosField : ZoneModule
{
    private static readonly IReadOnlyDictionary<uint, CastCorrections.Entry> Table = new Dictionary<uint, CastCorrections.Entry>
    {
        [(uint)AID.TheDragonsVoice] = new(_ => new AOEShapeDonut(8f, 30f)),
    };

    private readonly CastCorrections casts;

    public AnemosField(WorldState ws) : base(ws) => this.casts = new CastCorrections(ws, Table);

    protected override void Dispose(bool disposing)
    {
        this.casts.Dispose();
        base.Dispose(disposing);
    }

    public override bool ReplacesGuess(uint action) => this.casts.Replaces(action);

    public override void CalculateAIHints(int playerSlot, Actor player, AIHints hints) => this.casts.AddForbiddenZones(hints);
}
