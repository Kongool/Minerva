namespace Minerva.Generation;

/// <summary>Resolves action and object ids to names from game data, so the generator emits readable enum members.</summary>
public interface INameResolver
{
    /// <summary>Display name for an action id, or null if unknown.</summary>
    string? ActionName(uint actionId);

    /// <summary>Display name for a BNpc/object id (OID), or null if unknown.</summary>
    string? ObjectName(uint oid);
}

/// <summary>Fallback resolver that knows no names — the generator falls back to <c>_id</c> members.</summary>
public sealed class NullNameResolver : INameResolver
{
    public string? ActionName(uint actionId) => null;
    public string? ObjectName(uint oid) => null;
}
