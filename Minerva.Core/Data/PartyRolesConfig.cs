namespace Minerva;

/// <summary>
/// Maps party members to the eight standard role slots (MT/OT/H1/H2/M1/M2/R1/R2).
/// Matches BossmodReborn's <c>PartyRolesConfig</c> surface used by modules (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
[ConfigDisplay(Name = "Party role assignments", Order = -100)]
public sealed class PartyRolesConfig : ConfigNode
{
    public enum Assignment { MT, OT, H1, H2, M1, M2, R1, R2, Unassigned }

    /// <summary>Role per party member, by content id. Populated from the role UI or over IPC.</summary>
    public Dictionary<ulong, Assignment> Assignments = [];

    /// <summary>Role assigned to the member with the given content id, or Unassigned.</summary>
    public Assignment this[ulong contentID] => this.Assignments.GetValueOrDefault(contentID, Assignment.Unassigned);

    /// <summary>The role each party slot plays: the assigned one where set, otherwise the one derived from the job.</summary>
    public Role[] EffectiveRolePerSlot(PartyState party)
    {
        var res = new Role[PartyState.MaxSlots];
        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            res[i] = this[party.Slots[i].ContentID] switch
            {
                Assignment.MT or Assignment.OT => Role.Tank,
                Assignment.H1 or Assignment.H2 => Role.Healer,
                Assignment.M1 or Assignment.M2 => Role.Melee,
                Assignment.R1 or Assignment.R2 => Role.Ranged,
                _ => party[i]?.Role ?? Role.None,
            };
        }
        return res;
    }

    /// <summary>The role each party slot holds; an empty or unassigned slot is <see cref="Assignment.Unassigned"/>.</summary>
    public Assignment[] AssignmentsPerSlot(PartyState party)
    {
        var res = new Assignment[PartyState.MaxSlots];
        for (var i = 0; i < PartyState.MaxSlots; ++i)
            res[i] = this[party.Slots[i].ContentID];
        return res;
    }

    /// <summary>
    /// Party slot for each role, indexed by <see cref="Assignment"/>. Empty when anyone is unassigned or two
    /// members hold the same role.
    /// </summary>
    public int[] SlotsPerAssignment(PartyState party)
    {
        var res = new int[(int)Assignment.Unassigned];
        Array.Fill(res, PartyState.MaxSlots);
        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            var r = this[party.Slots[i].ContentID];
            if (r == Assignment.Unassigned)
                return [];
            if (res[(int)r] != PartyState.MaxSlots)
                return []; // two members claim the same role
            res[(int)r] = i;
        }
        return res;
    }
}
