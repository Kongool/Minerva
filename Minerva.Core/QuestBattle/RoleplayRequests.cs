using System.Numerics;

namespace Minerva.QuestBattle;

/// <summary>
/// The queued actions that are requests and not advice, best first: published as
/// <c>Minerva.Hints.RoleplayActions</c> for the rotation plugin to press. That is every <see cref="Roleplay.AID"/>
/// action, a playing kit's duty actions, and everything while a quest script plays the duty. Ties keep the order
/// asked in.
/// </summary>
public static class RoleplayRequests
{
    public static (uint ActionId, ulong TargetId, float Priority, Vector3 TargetPos, float FacingRad)[] From(ActionQueue queue, bool questDriven = false, ClientState.DutyAction[]? kitDutyActions = null)
        => queue.Entries
            .Where(e => e.action.Type == ActionType.Spell && (questDriven || Enum.IsDefined(typeof(Roleplay.AID), e.action.ID) || IsDutyAction(kitDutyActions, e.action.ID)))
            .OrderByDescending(e => e.priority)
            .Select(e => (e.action.ID, e.target?.InstanceID ?? 0ul, e.priority, e.targetPos, e.facingAngle?.Rad ?? float.NaN))
            .ToArray();

    private static bool IsDutyAction(ClientState.DutyAction[]? duty, uint id)
    {
        if (duty == null || id == 0)
            return false;
        foreach (var d in duty)
            if (d.Action.ID == id)
                return true;
        return false;
    }
}
