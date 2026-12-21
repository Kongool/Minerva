namespace Minerva;

/// <summary>
/// Reports a recording's completion a short delay after a success signal. A brief loss of combat is not one: wipes,
/// deaths and temporary disengages must not stop a replay.
/// </summary>
public sealed class RecordingCompletionDetector
{
    private readonly TimeSpan gracePeriod;
    private readonly TimeSpan idleTimeout;
    private TimeSpan pendingFor;
    private TimeSpan outOfCombatFor;
    private bool completionPending;
    private bool sawCombat;

    public bool CompletionPending => this.completionPending;

    /// <param name="gracePeriod">How long to keep recording after the fight is known to be over.</param>
    /// <param name="idleTimeout">How long out of combat ends the recording by itself. Zero disables it.</param>
    public RecordingCompletionDetector(TimeSpan gracePeriod, TimeSpan idleTimeout = default)
    {
        if (gracePeriod < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(gracePeriod));
        if (idleTimeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleTimeout));
        this.gracePeriod = gracePeriod;
        this.idleTimeout = idleTimeout;
    }

    public void Reset()
    {
        this.completionPending = false;
        this.pendingFor = TimeSpan.Zero;
        this.outOfCombatFor = TimeSpan.Zero;
        this.sawCombat = false;
    }

    /// <summary>
    /// Feed the player's combat state. Once combat has been seen, staying out of it for the whole idle timeout ends the
    /// recording: a fight with no death to detect (a FATE boss that despawns) has to end somehow.
    /// </summary>
    public void NoteCombat(bool inCombat, TimeSpan elapsed)
    {
        if (this.idleTimeout <= TimeSpan.Zero)
            return;

        if (inCombat)
        {
            this.sawCombat = true;
            this.outOfCombatFor = TimeSpan.Zero;
            return;
        }

        if (!this.sawCombat || this.completionPending)
            return;

        if (elapsed > TimeSpan.Zero)
            this.outOfCombatFor += elapsed;
        if (this.outOfCombatFor >= this.idleTimeout)
            this.SignalCompletion();
    }

    /// <summary>Mark the encounter as positively completed (duty success or confirmed final boss death).</summary>
    public void SignalCompletion()
    {
        // Idempotent: the boss's death is polled every frame, and restarting the countdown each time would never end it.
        if (this.completionPending)
            return;

        this.completionPending = true;
        this.pendingFor = TimeSpan.Zero;
    }

    /// <summary>Advance the post-completion delay; true is returned exactly once.</summary>
    public bool Update(TimeSpan elapsed)
    {
        if (!this.completionPending)
            return false;

        if (elapsed > TimeSpan.Zero)
            this.pendingFor += elapsed;
        if (this.pendingFor < this.gracePeriod)
            return false;

        this.Reset();
        return true;
    }
}
