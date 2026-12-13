using System.Collections.Generic;
using Minerva;

namespace Minerva.Automation;

/// <summary>
/// Something that can walk the local character. The AI decides where; this decides how -- raw input
/// override, or a navmesh follower when one is loaded.
/// </summary>
public interface IMovementController
{
    void MoveTo(WPos target);
    void MoveTo(WPos target, IReadOnlyList<WPos>? route);
    void Stop();
    void Face(Angle direction);

    /// <summary>Walk a long route with its heights -- a quest battle's way to the next room -- through the navmesh
    /// follower. Called every frame while travelling; re-issued only when the route changes.</summary>
    void Travel(IReadOnlyList<Vector3> path);

    /// <summary>A route is running in the navmesh follower that Minerva did not issue: a duty runner owns the feet.</summary>
    bool ForeignPathRunning { get; }

    /// <summary>Yalms left on the path the navmesh follower holds, whoever issued it; 0 when idle or unknown.</summary>
    float FollowerRemaining { get; }

    /// <summary>The steer handed to the follower was gone before it could be renewed, within the last second.</summary>
    bool FollowerTaken { get; }

    /// <summary>Which mover the last <see cref="MoveTo"/> went through; <see cref="Mover.None"/> after <see cref="Stop"/>.</summary>
    Mover Mode { get; }

    /// <summary>The mover reports it is actually driving: a path running, or input written this frame. A
    /// steer that never becomes motion is the difference between this and the AI's own "steering".</summary>
    bool Busy { get; }
}

public sealed class NullMovementController : IMovementController
{
    public void MoveTo(WPos target) { }
    public void MoveTo(WPos target, IReadOnlyList<WPos>? route) { }
    public void Stop() { }
    public void Face(Angle direction) { }
    public void Travel(IReadOnlyList<Vector3> path) { }
    public Mover Mode => Mover.None;
    public bool Busy => false;
    public bool ForeignPathRunning => false;
    public float FollowerRemaining => 0f;
    public bool FollowerTaken => false;
}
