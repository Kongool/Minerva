namespace Minerva;

/// <summary>
/// Per-frame timing. <see cref="Duration"/> is the delta casts advance by; replays scale it with
/// <see cref="TickSpeedMultiplier"/>.
/// </summary>
public struct FrameState(DateTime timestamp, ulong qpc, uint index, float durationRaw, float duration, float tickSpeedMultiplier)
{
    public DateTime Timestamp = timestamp;
    public ulong QPC = qpc;
    public uint Index = index;
    public float DurationRaw = durationRaw;
    public float Duration = duration;
    public float TickSpeedMultiplier = tickSpeedMultiplier;
}
