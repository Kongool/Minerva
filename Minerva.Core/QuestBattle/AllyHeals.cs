namespace Minerva.QuestBattle;

/// <summary>
/// A healer keeps the duty's allied NPCs alive while a script plays a solo duty (Slings and Arrows fails when
/// Quimperain dies). Asked of the rotation plugin as the class's basic single-target heal
/// (<see cref="AIHints.ActionsToExecute"/>); not while playing a role-play kit, which heals with its own buttons.
/// </summary>
public static class AllyHeals
{
    /// <summary>An ally below this share of its HP is healed.</summary>
    public const float Below = 0.6f;

    /// <summary>The heals' range: asking for an ally further off would only stall the rotation.</summary>
    public const float Range = 30f;

    public static uint BasicHeal(Class c) => c switch
    {
        Class.CNJ or Class.WHM => (uint)WHM.AID.Cure,
        Class.SCH => (uint)SCH.AID.Physick,
        Class.AST => (uint)AST.AID.BeneficII, // the job starts at 30, past Benefic II's 26
        Class.SGE => (uint)SGE.AID.Diagnosis,
        _ => 0u,
    };

    /// <summary>Ask for the class's heal on the lowest allied NPC under <see cref="Below"/>; the one asked for, or null.</summary>
    public static Actor? Request(WorldState ws, Actor player, AIHints hints)
    {
        var heal = BasicHeal(player.Class);
        if (heal == 0 || player.FindStatus((uint)Roleplay.SID.RolePlaying) != null)
            return null;
        Actor? lowest = null;
        foreach (var a in ws.PartyAndAllies())
        {
            if (a.Type == ActorType.Player || !a.IsTargetable || a.HPRatio >= Below || (a.Position - player.Position).LengthSq() > Range * Range)
                continue;
            if (lowest == null || a.HPRatio < lowest.HPRatio)
                lowest = a;
        }
        if (lowest != null)
            hints.ActionsToExecute.Push(ActionID.MakeSpell(heal), lowest, ActionQueue.Priority.High);
        return lowest;
    }
}
