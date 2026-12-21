using System.Collections.Generic;
using Minerva;
using Minerva.QuestBattle;

namespace Minerva.QuestBattle.Heavensward.ClassJobQuests.AST;

/// <summary>
/// Ewer Right (quest 2017); BossmodReborn has no script for it. One fight where the duty starts, with nothing to
/// walk to or click: <see cref="AllyHeals"/> keeps the two allies alive.
/// </summary>
[ZoneModuleInfo(BossModuleInfo.Maturity.WIP, 417)]
internal class EwerRight(WorldState ws) : QuestBattle(ws)
{
    public override List<QuestObjective> DefineObjectives(WorldState ws) => [];
}
