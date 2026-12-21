using System.Text.Json;

namespace Minerva;

/// <summary>
/// Turns an external roster into <see cref="PartyRolesConfig"/> entries, which Minerva has no auto-assign or
/// config UI to produce.
/// </summary>
public static class PartyRoleRoster
{
    /// <summary>
    /// Roster JSON to content-id/role pairs. Entries without a usable content id or role are skipped, and a role
    /// claimed by two members is dropped from both: picking one would send two players to the same tower.
    /// </summary>
    public static Dictionary<ulong, PartyRolesConfig.Assignment> Parse(string json)
    {
        var seen = new Dictionary<ulong, PartyRolesConfig.Assignment>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return seen;

        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;
            if (!entry.TryGetProperty("contentId", out var cid) || !cid.TryGetUInt64(out var contentId) || contentId == 0)
                continue;
            if (!entry.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String)
                continue;
            if (ParseAssignment(role.GetString()) is not { } assignment)
                continue;

            seen.TryAdd(contentId, assignment);
        }

        var used = new HashSet<PartyRolesConfig.Assignment>();
        var duplicated = new HashSet<PartyRolesConfig.Assignment>();
        foreach (var a in seen.Values)
            if (!used.Add(a))
                duplicated.Add(a);

        if (duplicated.Count > 0)
            foreach (var contentId in new List<ulong>(seen.Keys))
                if (duplicated.Contains(seen[contentId]))
                    seen.Remove(contentId);

        return seen;
    }

    /// <summary>The eight standard slots; anything else, the empty string included, is null.</summary>
    public static PartyRolesConfig.Assignment? ParseAssignment(string? role) => role switch
    {
        "MT" => PartyRolesConfig.Assignment.MT,
        "OT" => PartyRolesConfig.Assignment.OT,
        "H1" => PartyRolesConfig.Assignment.H1,
        "H2" => PartyRolesConfig.Assignment.H2,
        "M1" => PartyRolesConfig.Assignment.M1,
        "M2" => PartyRolesConfig.Assignment.M2,
        "R1" => PartyRolesConfig.Assignment.R1,
        "R2" => PartyRolesConfig.Assignment.R2,
        _ => null,
    };
}
