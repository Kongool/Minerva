using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Minerva;

/// <summary>A parsed replay's operations in time order, each stamped with its frame's real time.</summary>
public sealed class ReplayTimeline
{
    public required ulong QPF { get; init; }
    public required string GameVersion { get; init; }
    public required IReadOnlyList<(long Ticks, WorldState.Operation Op)> Ops { get; init; }

    /// <summary>The recording's own character, to seed <see cref="PartyState.PlayerInstanceID"/>; 0 in a log that lacks it.</summary>
    public ulong PlayerInstanceID { get; init; }

    public long StartTicks => this.Ops.Count > 0 ? this.Ops[0].Ticks : 0;
    public long EndTicks => this.Ops.Count > 0 ? this.Ops[^1].Ticks : 0;
    public long DurationTicks => System.Math.Max(0, this.EndTicks - this.StartTicks);
}

/// <summary>Replays a <see cref="ReplayRecorder"/> log through a fresh <see cref="WorldState"/>, offline.</summary>
public sealed class ReplayParser
{
    public WorldState World { get; }

    private ReplayParser(WorldState world) => this.World = world;

    public static ReplayParser Replay(TextReader reader, Action<WorldState>? onCreated = null)
    {
        var header = reader.ReadLine() ?? throw new InvalidDataException("empty replay");
        var (qpf, gameVersion, format, pov) = ParseHeader(header);
        var ws = new WorldState(qpf, gameVersion);
        ws.Party.PlayerInstanceID = pov;
        var parser = new ReplayParser(ws);
        onCreated?.Invoke(ws); // let observers subscribe before playback

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0)
                continue;
            var op = ParseLine(line, format);
            if (op != null)
                ws.Execute(op);
        }
        return parser;
    }

    /// <summary>Parses a log into a <see cref="ReplayTimeline"/> without executing it.</summary>
    public static ReplayTimeline ParseTimeline(TextReader reader)
    {
        var header = reader.ReadLine() ?? throw new InvalidDataException("empty replay");
        var (qpf, gameVersion, format, pov) = ParseHeader(header);

        var ops = new List<(long, WorldState.Operation)>();
        var frameTicks = 0L; // real time of the frame currently being read
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0)
                continue;
            var sp = line.IndexOf(' ');
            if (sp < 0)
                continue;
            var r = new OpTokenReader(line, sp + 1);
            var fourCC = r.FourCC;
            r.SkipTag();
            var op = Build(fourCC, r, format);
            if (op == null)
                continue;
            if (op is WorldState.OpFrameStart fs && fs.Frame.Timestamp.Ticks != 0)
                frameTicks = fs.Frame.Timestamp.Ticks; // frames define the clock; other ops inherit it
            // A recording started before the player was known has none in its header: the first seated in slot 0 is it.
            if (pov == 0 && op is PartyState.OpModify { Slot: 0 } seat && seat.Member.InstanceID != 0)
                pov = seat.Member.InstanceID;
            ops.Add((frameTicks, op));
        }
        return new ReplayTimeline { QPF = qpf, GameVersion = gameVersion, Ops = ops, PlayerInstanceID = pov };
    }

    /// <summary>The recorder revision from a log's first line; 0 if unstamped or not a Minerva replay.</summary>
    public static int RevisionOf(string headerLine)
    {
        try
        {
            var r = new OpTokenReader(headerLine);
            if (r.FourCC != ReplayRecorder.Magic)
                return 0;
            r.SkipTag();
            r.NextInt();    // format
            r.NextU64();    // qpf
            if (!r.HasMore) return 0;
            r.NextString(); // game version
            if (!r.HasMore) return 0;
            r.NextHex64();  // pov
            return r.HasMore ? r.NextInt() : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static (ulong qpf, string version, int format, ulong pov) ParseHeader(string header)
    {
        var r = new OpTokenReader(header);
        if (r.FourCC != ReplayRecorder.Magic)
            throw new InvalidDataException($"not a Minerva replay (got '{r.FourCC}')");
        r.SkipTag();
        var format = r.NextInt();
        var qpf = r.NextU64();
        var version = r.HasMore ? r.NextString() : "unknown";
        var pov = r.HasMore ? r.NextHex64() : 0uL;   // absent in logs written before the POV was recorded
        return (qpf, version, format, pov);
    }

    /// <summary>Version 1 packed EAnim as <c>p1 | (p2 &lt;&lt; 16)</c>; modules expect BossmodReborn's <c>(p1 &lt;&lt; 16) | p2</c>.</summary>
    private static uint FixEAnimOrder(uint state, int format)
        => format >= 2 ? state : ((state & 0xFFFFu) << 16) | (state >> 16);

    private static WorldState.Operation? ParseLine(string line, int format)
    {
        var sp = line.IndexOf(' ');
        if (sp < 0)
            return null;
        _ = long.Parse(line.AsSpan(0, sp), CultureInfo.InvariantCulture); // line timestamp (informational)
        var r = new OpTokenReader(line, sp + 1);
        var fourCC = r.FourCC;
        r.SkipTag();
        return Build(fourCC, r, format);
    }

    private static WorldState.Operation? Build(string tag, OpTokenReader r, int format) => tag switch
    {
        "FRAM" => BuildFrame(r),
        "ZONE" => new WorldState.OpZoneChange((ushort)r.NextU32(), (ushort)r.NextU32()),
        "ENVC" => new WorldState.OpMapEffect((byte)r.NextHex32(), r.NextHex32()),
        "FATE" => new WorldState.OpActiveFate(new FateState(r.NextU32(), new WPos(r.NextFloat(), r.NextFloat()), r.NextFloat())),
        "WAY+" => new WaymarkState.OpWaymarkChange((Waymark)r.NextU32(), new Vector3(r.NextFloat(), r.NextFloat(), r.NextFloat())),
        "WAY-" => new WaymarkState.OpWaymarkChange((Waymark)r.NextU32(), null),
        "DIRU" => new WorldState.OpDirectorUpdate(r.NextHex32(), r.NextHex32(), r.NextHex32(), r.NextHex32(), r.NextHex32(), r.NextHex32()),
        "RSV " or "RSV" => new WorldState.OpRSVData(r.NextString(), r.NextString()),
        "PAR " or "PAR" => new PartyState.OpModify(r.NextInt(), new PartyState.Member(r.NextHex64(), r.NextHex64())),

        "ACT+" => BuildCreate(r),
        "ACT-" => new ActorState.OpDestroy(r.NextHex64()),
        "NAME" => new ActorState.OpRename(r.NextHex64(), r.NextString(), r.NextU32()),
        "MOVE" => new ActorState.OpMove(r.NextHex64(), r.NextVec4()),
        "ACSZ" => new ActorState.OpSizeChange(r.NextHex64(), r.NextFloat()),
        "HP  " or "HP" => new ActorState.OpHPMP(r.NextHex64(), new ActorHPMP(r.NextU32(), r.NextU32(), r.NextU32(), r.NextU32(), r.NextU32())),
        "ATG+" => new ActorState.OpTargetable(r.NextHex64(), true),
        "ATG-" => new ActorState.OpTargetable(r.NextHex64(), false),
        "CLAS" => new ActorState.OpClassChange(r.NextHex64(), (Class)r.NextU32()),
        // the two animation bytes are trailing and optional: older logs carry the model byte alone
        "MDLS" => new ActorState.OpModelState(r.NextHex64(), (byte)r.NextU32(), r.HasMore ? (byte)r.NextU32() : (byte)0, r.HasMore ? (byte)r.NextU32() : (byte)0),
        "ATML" => new ActorState.OpActionTimeline(r.NextHex64(), (ushort)r.NextU32()),
        "ESTA" => new ActorState.OpEventState(r.NextHex64(), (byte)r.NextU32()),
        "RFLG" => new ActorState.OpRenderflags(r.NextHex64(), (int)r.NextHex32()),
        "EOBS" => new ActorState.OpActorEState(r.NextHex64(), (ushort)r.NextU32()),
        "EOBA" => new ActorState.OpActorEAnim(r.NextHex64(), FixEAnimOrder(r.NextHex32(), format)),
        "FRAY" => new ActorState.OpForayInfo(r.NextHex64(), new ActorForayInfo((byte)r.NextU32(), (byte)r.NextU32())),
        "DIE+" => new ActorState.OpDead(r.NextHex64(), true),
        "DIE-" => new ActorState.OpDead(r.NextHex64(), false),
        "COM+" => new ActorState.OpCombat(r.NextHex64(), true),
        "COM-" => new ActorState.OpCombat(r.NextHex64(), false),
        "TARG" => new ActorState.OpTarget(r.NextHex64(), r.NextHex64()),
        "TETH" => new ActorState.OpTether(r.NextHex64(), new ActorTetherInfo(r.NextU32(), r.NextHex64())),
        "CST+" => BuildCastInfo(r),
        "CST-" => new ActorState.OpCastInfo(r.NextHex64(), null),
        "CST!" => BuildCastEvent(r, format),
        "IEFF" => BuildIncomingEffect(r),
        "STA+" => BuildStatusGain(r),
        "STA-" => BuildStatusLose(r),
        "ICON" => new ActorState.OpIcon(r.NextHex64(), r.NextU32(), r.NextHex64()),
        "VFX " or "VFX" => new ActorState.OpVFX(r.NextHex64(), r.NextU32(), r.NextHex64()),
        "DODG" => OpDodgeDecision.Read(r),
        _ => null, // unknown/ignored op
    };

    private static WorldState.Operation BuildFrame(OpTokenReader r)
    {
        var prevMs = r.NextFloat();
        var tsTicks = (long)r.NextU64();
        var qpc = r.NextU64();
        var index = r.NextU32();
        var duration = r.NextFloat();
        var frame = new FrameState(new DateTime(tsTicks, DateTimeKind.Utc), qpc, index, duration, duration, 1f);
        return new WorldState.OpFrameStart(frame, TimeSpan.FromMilliseconds(prevMs));
    }

    private static WorldState.Operation BuildCreate(OpTokenReader r)
    {
        var id = r.NextHex64();
        var oid = r.NextHex32();
        var spawnIndex = r.NextInt();
        var name = r.NextString();
        var nameID = r.NextU32();
        var type = (ActorType)r.NextHex32();
        var posRot = r.NextVec4();
        var radius = r.NextFloat();
        var targetable = r.NextBool();
        var ally = r.NextBool();
        var owner = r.NextHex64();
        return new ActorState.OpCreate(id, oid, spawnIndex, name, nameID, type, posRot, radius, default, targetable, ally, owner);
    }

    private static WorldState.Operation BuildCastInfo(OpTokenReader r)
    {
        var id = r.NextHex64();
        var cast = new ActorCastInfo
        {
            Action = ActionID.MakeSpell(r.NextHex32()),
            TargetID = r.NextHex64(),
            Rotation = r.NextAngleDeg(),
            ElapsedTime = r.NextFloat(),
            TotalTime = r.NextFloat(),
        };
        // optional: recordings made before the cast location was captured simply end here
        if (r.HasMore)
        {
            var loc = r.NextVec4();
            cast.Location = new Vector3(loc.X, loc.Y, loc.Z);
        }
        // optional too: recordings made before revision 6 carry no interruptible flag
        if (r.HasMore)
            cast.Interruptible = r.NextBool();

        return new ActorState.OpCastInfo(id, cast);
    }

    private static WorldState.Operation BuildCastEvent(OpTokenReader r, int format)
    {
        var id = r.NextHex64();
        var action = ActionID.MakeSpell(r.NextHex32());
        var target = r.NextHex64();
        var rotation = r.NextAngleDeg();
        var seq = r.NextU32();
        // Format 3 added the caster's position when it fired.
        var source = format >= 3 && r.HasMore ? r.NextVec4() : default;
        // Format 4 added where it was aimed.
        var aim = format >= 4 && r.HasMore ? r.NextVec4() : default;
        var ev = new ActorCastEvent(action, target, rotation, new Vector3(aim.X, aim.Y, aim.Z), seq, new Vector3(source.X, source.Y, source.Z));
        // targets are optional: recordings made before they were captured simply end here
        if (r.HasMore)
        {
            var count = r.NextInt();
            for (var i = 0; i < count && r.HasMore; ++i)
            {
                var targetID = r.NextHex64();
                var effects = new ulong[ActorCastEvent.Target.MaxEffects];
                for (var j = 0; j < effects.Length && r.HasMore; ++j)
                    effects[j] = r.NextHex64();
                ev.Targets.Add(new ActorCastEvent.Target(targetID, effects));
            }
        }
        return new ActorState.OpCastEvent(id, ev);
    }

    private static WorldState.Operation BuildIncomingEffect(OpTokenReader r)
    {
        var id = r.NextHex64();
        var index = r.NextInt();
        var seq = r.NextU32();
        var targetIndex = r.NextInt();
        var source = r.NextHex64();
        var action = ActionID.MakeSpell(r.NextHex32());
        var effects = new ulong[ActorCastEvent.Target.MaxEffects];
        for (var i = 0; i < effects.Length && r.HasMore; ++i)
            effects[i] = r.NextHex64();
        return new ActorState.OpIncomingEffect(id, index, new ActorIncomingEffect(seq, targetIndex, source, action, effects));
    }

    private static WorldState.Operation BuildStatusGain(OpTokenReader r)
    {
        var id = r.NextHex64();
        var index = r.NextInt();
        var status = new ActorStatus(r.NextU32(), (ushort)r.NextHex32(), default, r.NextHex64());
        return new ActorState.OpStatus(id, index, status);
    }

    private static WorldState.Operation BuildStatusLose(OpTokenReader r)
    {
        var id = r.NextHex64();
        var index = r.NextInt();
        return new ActorState.OpStatus(id, index, default);
    }
}
