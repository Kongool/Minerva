using System.Runtime.InteropServices;

namespace Minerva;

/// <summary>
/// Helpers that mirror BossmodReborn utilities so ported modules compile unchanged (BSD-3; see
/// THIRD-PARTY-NOTICES.txt).
/// </summary>
public static class RaidExtensions
{
    public static ref T Ref<T>(this List<T> list, int index) => ref CollectionsMarshal.AsSpan(list)[index];

    public static BitMask Mask(this (int slot, Actor actor)[] party)
    {
        var m = default(BitMask);
        for (var i = 0; i < party.Length; ++i)
            m.Set(party[i].slot);
        return m;
    }

    public static IEnumerable<(int slot, Actor actor)> WhereSlot(this (int slot, Actor actor)[] party, Func<int, bool> predicate)
    {
        for (var i = 0; i < party.Length; ++i)
            if (predicate(party[i].slot))
                yield return party[i];
    }

    public static IEnumerable<(int slot, Actor actor)> WhereActor(this (int slot, Actor actor)[] party, Func<Actor, bool> predicate)
    {
        for (var i = 0; i < party.Length; ++i)
            if (predicate(party[i].actor))
                yield return party[i];
    }

    public static IEnumerable<Actor> Actors(this IEnumerable<(int slot, Actor actor)> party)
    {
        foreach (var p in party)
            yield return p.actor;
    }

    /// <summary>Null if the sequence is empty.</summary>
    public static Actor? Closest(this IEnumerable<Actor> actors, WPos pos)
    {
        Actor? best = null;
        var bestSq = float.MaxValue;
        foreach (var a in actors)
        {
            var d = (a.Position - pos).LengthSq();
            if (d < bestSq) { bestSq = d; best = a; }
        }
        return best;
    }
}

/// <summary>Sorting helpers matching BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).</summary>
public static class SortHelpers
{
    public static void SortAOEByActivation(List<AOEInstance> aoes)
        => aoes.Sort(static (a, b) => a.Activation.CompareTo(b.Activation));

    public static void SortKnockbacksByActivation(List<Components.GenericKnockback.Knockback> list)
        => list.Sort(static (a, b) => a.Activation.CompareTo(b.Activation));

    /// <summary>By owning actor, so a component can pair an AOE with its caster by list position.</summary>
    public static void SortAOEsByActorID(List<AOEInstance> aoes)
        => aoes.Sort(static (a, b) => a.ActorID.CompareTo(b.ActorID));

    /// <summary>Newest first.</summary>
    public static void SortActorsByIDDescending(List<Actor> actors)
        => actors.Sort(static (a, b) => b.InstanceID.CompareTo(a.InstanceID));

    public static void SortActorsByID(List<Actor> actors)
        => actors.Sort(static (a, b) => a.InstanceID.CompareTo(b.InstanceID));
}
