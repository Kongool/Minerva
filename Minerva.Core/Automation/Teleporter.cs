namespace Minerva.Pathfinding;

/// <summary>
/// A pair of points a fight lets you cross between (the wolf platforms in M08S). Recorded only: the pathfinder
/// does not route through them. Shaped like BossmodReborn's so ported modules construct it unchanged.
/// </summary>
public readonly struct Teleporter(WPos entrance, WPos exit, float radius, bool bidirectional, float useTime = 0f, float notBeforeG = 0f)
{
    public readonly WPos Entrance = entrance;
    public readonly WPos Exit = exit;
    public readonly float Radius = radius;
    public readonly bool Bidirectional = bidirectional;
    public readonly float UseTime = useTime;
    public readonly float NotBeforeG = notBeforeG;
}
