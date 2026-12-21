namespace Minerva;

/// <summary>
/// The game world as plain data. It changes only through <see cref="Operation"/>s, each announced on
/// <see cref="Modified"/>, so the state stream can be recorded and replayed.
/// </summary>
public sealed class WorldState
{
    public readonly ulong QPF;
    public readonly string GameVersion;
    public FrameState Frame;
    public ushort CurrentZone;
    public ushort CurrentCFCID;
    public readonly Dictionary<string, string> RSVEntries = [];
    public readonly ActorState Actors = new();
    public readonly PartyState Party;

    /// <summary>The local client's own state, filled by the game sync; left at its defaults in a replay.</summary>
    public readonly ClientState Client = new();

    public DateTime CurrentTime => this.Frame.Timestamp;
    public DateTime FutureTime(double deltaSeconds) => this.Frame.Timestamp.AddSeconds(deltaSeconds);

    public WorldState(ulong qpf, string gameVersion)
    {
        this.QPF = qpf;
        this.GameVersion = gameVersion;
        this.Party = new(this.Actors);
    }

    /// <summary>
    /// The dodge engine's latest decision, from <see cref="OpDodgeDecision"/>. <c>Known</c> is false until one has
    /// been applied.
    /// </summary>
    public DodgeDecision LastDodge;

    public readonly Event<Operation> Modified = new();

    /// <summary>A single, self-applying, self-serializing change to the world state.</summary>
    public abstract class Operation
    {
        /// <summary>Filled with <see cref="CurrentTime"/> when executed; convenient for replays.</summary>
        public DateTime Timestamp;

        internal void Execute(WorldState ws)
        {
            this.Exec(ws);
            this.Timestamp = ws.CurrentTime;
        }

        protected abstract void Exec(WorldState ws);

        public abstract void Write(OperationOutput o);

        public override string ToString()
        {
            var o = new OperationOutput();
            this.Write(o);
            return o.ToString();
        }
    }

    public void Execute(Operation op)
    {
        op.Execute(this);
        this.Modified.Fire(op);
    }

    /// <summary>Ops that would rebuild the current state from a default-constructed one (snapshot).</summary>
    public List<Operation> CompareToInitial()
    {
        List<Operation> ops = [];
        if (this.CurrentTime != default)
            ops.Add(new OpFrameStart(this.Frame, default));
        if (this.CurrentZone != default || this.CurrentCFCID != default)
            ops.Add(new OpZoneChange(this.CurrentZone, this.CurrentCFCID));
        foreach (var (k, v) in this.RSVEntries)
            ops.Add(new OpRSVData(k, v));
        foreach (var (k, v) in this.MapEffectStates)
            ops.Add(new OpMapEffect(k, v));
        if (this.ActiveFate.Radius > 0f)
            ops.Add(new OpActiveFate(this.ActiveFate));
        ops.AddRange(this.Waymarks.CompareToInitial());
        ops.AddRange(this.Actors.CompareToInitial());
        ops.AddRange(this.Party.CompareToInitial());
        // Dodge rows are written only on change, so a steer already under way would otherwise leave no trace.
        if (this.LastDodge.Known)
            ops.Add(new OpDodgeDecision(this.LastDodge));
        return ops;
    }

    public readonly Event<OpFrameStart> FrameStarted = new();
    public sealed class OpFrameStart(in FrameState frame, TimeSpan prevUpdateTime) : Operation
    {
        public readonly FrameState Frame = frame;
        public readonly TimeSpan PrevUpdateTime = prevUpdateTime;

        protected override void Exec(WorldState ws)
        {
            ws.Frame = this.Frame;
            ws.Actors.Tick(this.Frame);
            ws.FrameStarted.Fire(this);
        }
        public override void Write(OperationOutput o) => o.Tag("FRAM").Emit(this.PrevUpdateTime.TotalMilliseconds.ToString("f3")).Emit((ulong)this.Frame.Timestamp.Ticks).Emit(this.Frame.QPC).Emit(this.Frame.Index).Emit(this.Frame.Duration);
    }

    public readonly Event<OpZoneChange> CurrentZoneChanged = new();
    public sealed class OpZoneChange(ushort zone, ushort cfcID) : Operation
    {
        public readonly ushort Zone = zone;
        public readonly ushort CFCID = cfcID;

        protected override void Exec(WorldState ws)
        {
            ws.CurrentZone = this.Zone;
            ws.CurrentCFCID = this.CFCID;
            ws.CurrentZoneChanged.Fire(this);
        }
        public override void Write(OperationOutput o) => o.Tag("ZONE").Emit((uint)this.Zone).Emit((uint)this.CFCID);
    }

    /// <summary>The FATE the player is standing in, with the game's own centre and radius. Radius 0 means not in one.</summary>
    public FateState ActiveFate;

    public readonly WaymarkState Waymarks = new();

    /// <summary>Last state seen for each map-effect index, so a recording opens with the floor as it stands.</summary>
    public readonly Dictionary<byte, uint> MapEffectStates = [];

    public readonly Event<OpActiveFate> ActiveFateChanged = new();
    public sealed class OpActiveFate(FateState fate) : Operation
    {
        public readonly FateState Fate = fate;

        protected override void Exec(WorldState ws)
        {
            ws.ActiveFate = this.Fate;
            ws.ActiveFateChanged.Fire(this);
        }

        public override void Write(OperationOutput o)
            => o.Tag("FATE").Emit(this.Fate.ID).Emit(this.Fate.Center.X).Emit(this.Fate.Center.Z).Emit(this.Fate.Radius);
    }

    public readonly Event<OpMapEffect> MapEffect = new();
    /// <summary>Arena environment change (ENVC packet): a slot takes a new state.</summary>
    public sealed class OpMapEffect(byte index, uint state) : Operation
    {
        public readonly byte Index = index;
        public readonly uint State = state;

        protected override void Exec(WorldState ws)
        {
            ws.MapEffectStates[this.Index] = this.State;
            ws.MapEffect.Fire(this);
        }

        public override void Write(OperationOutput o) => o.Tag("ENVC").Emit((uint)this.Index, "X2").Emit(this.State, "X8");
    }

    /// <summary>Director state update (boss-fight controller): ids + up to four params. Event-only.</summary>
    public readonly Event<OpDirectorUpdate> DirectorUpdate = new();
    public sealed class OpDirectorUpdate(uint directorID, uint updateID, uint p1, uint p2, uint p3, uint p4) : Operation
    {
        public readonly uint DirectorID = directorID;
        public readonly uint UpdateID = updateID;
        public readonly uint Param1 = p1;
        public readonly uint Param2 = p2;
        public readonly uint Param3 = p3;
        public readonly uint Param4 = p4;

        protected override void Exec(WorldState ws) => ws.DirectorUpdate.Fire(this);
        public override void Write(OperationOutput o) => o.Tag("DIRU").Emit(this.DirectorID, "X8").Emit(this.UpdateID, "X8").Emit(this.Param1, "X8").Emit(this.Param2, "X8").Emit(this.Param3, "X8").Emit(this.Param4, "X8");
    }

    /// <summary>Restricted-string-value data: resolves an RSV key to its literal (some action/status names arrive this way).</summary>
    public readonly Event<OpRSVData> RSVDataReceived = new();
    public sealed class OpRSVData(string key, string value) : Operation
    {
        public readonly string Key = key;
        public readonly string Value = value;

        protected override void Exec(WorldState ws)
        {
            ws.RSVEntries[this.Key] = this.Value;
            ws.RSVDataReceived.Fire(this);
        }
        public override void Write(OperationOutput o) => o.Tag("RSV ").Emit(this.Key).Emit(this.Value);
    }
}
