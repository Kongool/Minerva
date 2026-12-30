using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Ipc;

namespace Minerva.Automation;

/// <summary>
/// Keeps a <see cref="MeshGround"/> around the player from Ariadne's <c>Query.Mesh.ReachableCells</c>, so the
/// guessed-arena dodge can cross ground nobody has stood on yet. Asked at most once a second and read back on a
/// later frame; on any failure there is no mesh ground.
/// </summary>
internal sealed class MeshGroundFeed
{
    /// <summary>The trash dodge looks 30 yalms out (TrashHorizon); ten more covers a second of walking between asks.</summary>
    private const float Radius = 40f;

    private static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(1);

    /// <summary>An answer older than this is from somewhere else: footprints alone rather than a stale grid.</summary>
    private static readonly TimeSpan TrustFor = TimeSpan.FromSeconds(5);

    private ICallGateSubscriber<Vector3, float, float, float, float,
        Task<(string, Vector3, Vector2, float, int, int, int[], float[], byte[], bool)>>? gate;

    private volatile MeshGround? latest;
    private int asking;
    private DateTime nextAsk;
    private ushort zone;
    private bool announced;

    /// <summary>The mesh ground to use this frame, or null. Wall-clock time: the answer is stamped when it arrives.</summary>
    public MeshGround? For(ushort territory, ushort cfcId, bool inCombat, Vector3 player)
    {
        var now = DateTime.UtcNow;
        if (!MeshGround.UsedIn(territory, cfcId, inCombat))
        {
            this.latest = null;
            return null;
        }

        if (territory != this.zone)
        {
            this.zone = territory;
            this.latest = null;
            this.announced = false;
        }

        if (now >= this.nextAsk && Interlocked.CompareExchange(ref this.asking, 1, 0) == 0)
        {
            this.nextAsk = now + AskEvery;
            this.Ask(territory, player);
        }

        var ground = this.latest;
        if (ground == null || ground.Zone != territory || now - ground.FetchedAt > TrustFor)
            return null;
        if (!this.announced)
        {
            this.announced = true;
            Service.Log.Information($"Minerva: navmesh ground in use here ({ground.Count} reachable cells within {Radius:0}y), alongside known ground.");
        }
        return ground;
    }

    private void Ask(ushort territory, Vector3 player)
    {
        Task<(string, Vector3, Vector2, float, int, int, int[], float[], byte[], bool)> task;
        try
        {
            this.gate ??= Service.PluginInterface.GetIpcSubscriber<Vector3, float, float, float, float,
                Task<(string, Vector3, Vector2, float, int, int, int[], float[], byte[], bool)>>("Ariadne.Query.Mesh.ReachableCells");
            task = this.gate.InvokeFunc(player, Radius, KnownGround.Cell, float.NaN, float.NaN);
        }
        catch
        {
            // Ariadne not loaded, or too old for the gate: no mesh ground, ask again in a second
            Volatile.Write(ref this.asking, 0);
            return;
        }

        task.ContinueWith(t =>
        {
            try
            {
                if (t.IsCompletedSuccessfully && t.Result is var (result, _, origin, cellSize, width, depth, columns, _, states, _) && result == "ok")
                    this.latest = MeshGround.FromGrid(territory, DateTime.UtcNow, origin, cellSize, width, depth, columns, states);
            }
            catch
            {
                // an answer we cannot read is no answer
            }
            finally
            {
                Volatile.Write(ref this.asking, 0);
            }
        }, TaskScheduler.Default);
    }
}
