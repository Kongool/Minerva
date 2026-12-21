namespace Minerva;

using System.Runtime.InteropServices;

/// <summary>
/// Span access over a <see cref="List{T}"/>, under the name BossmodReborn modules use.
/// </summary>
public static class ListExtensions
{
    /// <summary>The list's backing store as a span, without copying; invalid once the list's capacity changes.</summary>
    public static Span<T> AsSpan<T>(this List<T> list) => CollectionsMarshal.AsSpan(list);

    /// <summary>The element at <paramref name="index"/>, or <c>default</c> when out of range: a party slot can be -1.</summary>
    public static T? BoundSafeAt<T>(this T[] array, int index)
        => index >= 0 && index < array.Length ? array[index] : default;

    public static T? BoundSafeAt<T>(this List<T> list, int index)
        => index >= 0 && index < list.Count ? list[index] : default;
}

/// <summary>
/// Array helpers under the names BossmodReborn modules use.
/// </summary>
public static class ArrayExtensions
{
    /// <summary>The array reversed, as a new array; the original is left alone.</summary>
    public static T[] ReverseArray<T>(this T[] source)
    {
        var copy = (T[])source.Clone();
        Array.Reverse(copy);
        return copy;
    }
}

/// <summary>
/// Vector helpers under the names BossmodReborn modules use.
/// </summary>
public static class ListHelpers
{
    public static void AddIfNonNull<T>(this List<T> list, T? value) where T : class
    {
        if (value != null)
            list.Add(value);
    }
}

public static class VectorExtensions
{
    /// <summary>The position half of an actor's <c>PosRot</c>, dropping the rotation in W.</summary>
    public static System.Numerics.Vector3 XYZ(this System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z);
}
