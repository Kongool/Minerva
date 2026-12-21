namespace Minerva;

/// <summary>The parts of the local client's state that boss modules ask about.</summary>
public sealed class ClientState
{
    /// <summary>The game gives a duty at most this many; only the first two carry charges.</summary>
    public const int NumDutyActions = 5;

    /// <summary>An action granted by the duty rather than by the job, such as a Bozja lost action.</summary>
    public readonly record struct DutyAction(ActionID Action, byte CurCharges, byte MaxCharges);

    /// <summary>The duty's actions, in slot order. Empty entries are <c>default</c>, with an action id of 0.</summary>
    public readonly DutyAction[] DutyActions = new DutyAction[NumDutyActions];

    /// <summary>The action the game's combo continues from, 0 when none. Set by the sync each frame; not recorded.</summary>
    public uint ComboAction;

    /// <summary>
    /// The current job gauge's 16 bytes past its vtable, as BossmodReborn keeps them. Set by the sync each frame;
    /// not recorded.
    /// </summary>
    public ulong GaugeLow, GaugeHigh;

    /// <summary>The gauge as a FFXIVClientStructs gauge struct, whose fields start 8 bytes in, past the vtable.</summary>
    public T GetGauge<T>() where T : unmanaged
    {
        Span<ulong> raw = stackalloc ulong[4];
        raw[1] = this.GaugeLow;
        raw[2] = this.GaugeHigh;
        return MemoryMarshal.Read<T>(MemoryMarshal.AsBytes(raw));
    }

    /// <summary>Seconds until an action is off cooldown, answered by the plugin; null offline, where all is ready.</summary>
    public static Func<ActionID, float>? RecastQuery;

    /// <summary>Seconds until <paramref name="action"/> can be used again; 0 when ready or unknown.</summary>
    public float ReadyIn(ActionID action) => RecastQuery?.Invoke(action) ?? 0f;

    public bool HasDutyActions
    {
        get
        {
            for (var i = 0; i < NumDutyActions; ++i)
                if (this.DutyActions[i].Action.ID != 0)
                    return true;
            return false;
        }
    }
}
