using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Minerva;

/// <summary>
/// Writes a live <see cref="WorldState"/> to a text log, one line per operation:
/// <c>&lt;timestampTicks&gt; &lt;serialized-op&gt;</c>. <see cref="ReplayParser"/> reads it back.
/// </summary>
public sealed class ReplayRecorder : IDisposable
{
    public const string Magic = "MINERVA-REPLAY";
    /// <summary>
    /// Log format. 2: EAnim state is <c>(p1 &lt;&lt; 16) | p2</c> as in BossmodReborn; the parser swaps a version-1 log's.
    /// 3: a cast event carries its caster's position, between the sequence and the target count. 4: then its aim point.
    /// </summary>
    public const int Version = 4;

    /// <summary>
    /// How much the recorder captures; bump it whenever it writes something new, so the purge can retire older logs.
    /// 0: unstamped. 2: cast events carry the caster's position. 3: the dodge decision carries its uptime target.
    /// 4: cast events carry the aim point. 5: the dodge decision carries the Sprint request. 6: casts carry interruptible.
    /// </summary>
    public const int Revision = 6;

    private readonly WorldState ws;
    private readonly TextWriter writer;
    private readonly EventSubscription subscription;
    private readonly bool excludeOtherPlayers;
    private readonly ulong localPlayerId;
    private readonly HashSet<ulong> dropped = []; // actor ids whose ops we're skipping (other players/pets)
    private int opCount;

    public int OpCount => this.opCount;

    public ReplayRecorder(WorldState ws, TextWriter writer, bool excludeOtherPlayers = false, ulong localPlayerId = 0)
    {
        this.ws = ws;
        this.writer = writer;
        this.excludeOtherPlayers = excludeOtherPlayers;
        this.localPlayerId = localPlayerId;

        // The POV and the revision are trailing and optional: older logs end before them.
        writer.WriteLine($"{Magic} {Version} {ws.QPF} {Quote(ws.GameVersion)} {localPlayerId:X} {Revision}");

        // snapshot current state first, so a mid-fight recording is self-contained
        foreach (var op in ws.CompareToInitial())
            this.Record(op);

        this.subscription = ws.Modified.Subscribe(this.Record);
    }

    private void Record(WorldState.Operation op)
    {
        if (this.excludeOtherPlayers)
        {
            if (op is ActorState.OpCreate create && !this.KeepActor(create.InstanceID, create.Type, create.OwnerID))
            {
                this.dropped.Add(create.InstanceID);
                return;
            }
            if (op is ActorState.Operation actorOp && this.dropped.Contains(actorOp.InstanceID))
            {
                if (op is ActorState.OpDestroy)
                    this.dropped.Remove(actorOp.InstanceID);
                return;
            }
        }
        this.Write(op);

        // A recording started before the player is known drops the player itself: readmit it once seated or identified.
        if (this.dropped.Count != 0)
        {
            if (op is PartyState.OpModify seated && seated.Member.InstanceID != 0)
                this.Readmit(seated.Member.InstanceID, op.Timestamp);
            if (this.ws.Party.PlayerInstanceID != 0)
                this.Readmit(this.ws.Party.PlayerInstanceID, op.Timestamp);
        }
    }

    private void Readmit(ulong instanceID, DateTime now)
    {
        if (!this.dropped.Remove(instanceID) || this.ws.Actors.Find(instanceID) is not { } actor)
            return;
        var ops = new List<WorldState.Operation>();
        ActorState.Snapshot(actor, ops);
        foreach (var o in ops)
        {
            o.Timestamp = now;
            this.Write(o);
        }
    }

    // Of players and pets, keep only the POV player, their pet and party members.
    // The pet matters: a Crucible familiar takes hits for the beastmaster under Cover.
    private bool KeepActor(ulong instanceID, ActorType type, ulong ownerID)
    {
        if (type is not (ActorType.Player or ActorType.Pet or ActorType.Chocobo or ActorType.Companion))
            return true;
        if (instanceID == this.localPlayerId || instanceID == this.ws.Party.PlayerInstanceID)
            return true;
        if (ownerID != 0 && (ownerID == this.localPlayerId || ownerID == this.ws.Party.PlayerInstanceID))
            return true;
        foreach (var slot in this.ws.Party.Slots)
            if (slot.InstanceID == instanceID)
                return true;
        return false;
    }

    private void Write(WorldState.Operation op)
    {
        var o = new OperationOutput();
        op.Write(o);
        this.writer.Write(op.Timestamp.Ticks.ToString(CultureInfo.InvariantCulture));
        this.writer.Write(' ');
        this.writer.WriteLine(o.ToString());
        this.opCount++;
    }

    private static string Quote(string s) => s.IndexOf(' ') < 0 && s.Length > 0 ? s : $"\"{s}\"";

    public void Dispose()
    {
        this.subscription.Dispose();
        this.writer.Flush();
    }
}
