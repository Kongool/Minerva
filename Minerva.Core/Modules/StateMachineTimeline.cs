namespace Minerva;

/// <summary>Timeline surface for ported modules — see <see cref="StateMachineBuilder.State"/>.</summary>
public abstract partial class StateMachineBuilder
{
    /// <summary>
    /// One state of a fight's timeline: BossmodReborn's <c>StateMachine.State</c> and its builder wrapper in one. Its
    /// exit actions must run: a component that remembers goes wrong if left on for the whole phase (Another Mount
    /// Rokkon's Gorai).
    /// </summary>
    public sealed class State
    {
        private readonly ModuleBase module;

        internal State(ModuleBase module, PhaseDef phase, uint id, string name, float duration)
        {
            this.module = module;
            this.Phase = phase;
            this.ID = id;
            this.Name = name;
            this.Raw = new StateRaw(duration);
        }

        public readonly uint ID;
        public readonly string Name;

        /// <summary>Expected duration in seconds, as the module author declared it.</summary>
        public float Duration => this.Raw.Duration;

        /// <summary>Hint flags the module attached to this state's end (raidwide, tankbuster, knockback, downtime…).</summary>
        public StateMachine.StateHint Hints { get; private set; }

        /// <summary>BossmodReborn's <c>state.Raw</c>: the hooks a ported states file sets directly.</summary>
        public StateRaw Raw { get; }

        public PhaseDef Phase { get; }

        /// <summary>The states this one can hand over to: one for a chain, one per branch for a fork, none at the end.</summary>
        public State[]? NextStates { get; internal set; }

        internal Action? Enter;
        internal Action? Exit;

        public sealed class StateRaw(float duration)
        {
            /// <summary>The module author's note about what this state is.</summary>
            public string Comment = "";

            /// <summary>Expected duration in seconds.</summary>
            public float Duration = duration;

            /// <summary>Given seconds since the state began, the index in <see cref="NextStates"/> to move to, or -1 to stay.</summary>
            public Func<float, int>? Update;
        }

        public State OnEnter(Action action, bool condition = true)
        {
            if (condition)
                this.Enter += action;
            return this;
        }

        /// <summary>Runs when the state hands over, and also when its phase ends under it.</summary>
        public State OnExit(Action action, bool condition = true)
        {
            if (condition)
                this.Exit += action;
            return this;
        }

        public State ActivateOnEnter<T>(bool condition = true) where T : ModuleComponent => this.OnEnter(this.module.ActivateComponent<T>, condition);
        public State ActivateOnExit<T>(bool condition = true) where T : ModuleComponent => this.OnExit(this.module.ActivateComponent<T>, condition);
        public State DeactivateOnEnter<T>(bool condition = true) where T : ModuleComponent => this.OnEnter(this.module.DeactivateComponent<T>, condition);
        public State DeactivateOnExit<T>(bool condition = true) where T : ModuleComponent => this.OnExit(this.module.DeactivateComponent<T>, condition);
        public State ExecOnEnter<T>(Action<T> fn, bool condition = true) where T : ModuleComponent => this.OnEnter(this.ExecFor(fn), condition);
        public State ExecOnExit<T>(Action<T> fn, bool condition = true) where T : ModuleComponent => this.OnExit(this.ExecFor(fn), condition);

        /// <summary>A fresh instance of the component when this state hands over, so the next round starts from nothing.</summary>
        public State ResetComp<T>(bool condition = true) where T : ModuleComponent => this.OnExit(() =>
        {
            this.module.DeactivateComponent<T>();
            this.module.ActivateComponent<T>();
        }, condition);

        public State SetHint(StateMachine.StateHint h, bool condition = true)
        {
            if (condition)
                this.Hints |= h;
            return this;
        }

        public State ClearHint(StateMachine.StateHint h, bool condition = true)
        {
            if (condition)
                this.Hints &= ~h;
            return this;
        }

        private Action ExecFor<T>(Action<T> fn) where T : ModuleComponent => () =>
        {
            if (this.module.FindComponent<T>() is { } c)
                fn(c);
            else
                this.module.ReportError($"Component {typeof(T).Name} needed for state {this.ID:X} was not found");
        };
    }
}

/// <summary>
/// BossmodReborn's state machine. A phase change ends the active state, runs the phase's exit actions and clears
/// every component without <see cref="ModuleComponent.KeepOnPhaseChange"/>. A module with states starts on the
/// pull, so its timeouts count from the fight; one without starts when it is built.
/// </summary>
public sealed class StateMachine(ModuleBase module)
{
    private IReadOnlyList<StateMachineBuilder.PhaseDef> phases = [];

    /// <summary>Zero-based index of the phase running now, or -1 before the machine starts.</summary>
    public int ActivePhaseIndex { get; private set; } = -1;

    public StateMachineBuilder.PhaseDef? ActivePhase => this.ActivePhaseIndex >= 0 && this.ActivePhaseIndex < this.phases.Count ? this.phases[this.ActivePhaseIndex] : null;

    /// <summary>The state the fight is in, or null before the machine starts or in a phase with no states.</summary>
    public StateMachineBuilder.State? ActiveState { get; private set; }

    /// <summary>When <see cref="ActiveState"/> began.</summary>
    public DateTime LastTransition { get; private set; }

    /// <summary>When the current phase began; <c>default</c> before the machine starts.</summary>
    public DateTime PhaseEnteredAt { get; private set; }

    public bool Started { get; private set; }

    /// <summary>The last phase's own end has held: the module says its fight is over.</summary>
    public bool Finished { get; private set; }

    /// <summary>Seconds since the current phase began, or 0 before the machine starts.</summary>
    public float TimeSincePhaseEnter
        => this.PhaseEnteredAt == default ? 0f : (float)(module.World.CurrentTime - this.PhaseEnteredAt).TotalSeconds;

    /// <summary>Seconds since <see cref="ActiveState"/> began.</summary>
    public float TimeSinceTransition => (float)(module.World.CurrentTime - this.LastTransition).TotalSeconds;

    /// <summary>
    /// When the next state whose ending carries <paramref name="flag"/> will end, by the declared durations.
    /// <see cref="DateTime.MaxValue"/> when it cannot say: nothing active, a fork in the way, or the end of the chain.
    /// </summary>
    public DateTime NextTransitionWithFlag(StateHint flag)
    {
        var time = this.LastTransition;
        var next = this.ActiveState;
        while (next != null)
        {
            time = time.AddSeconds(next.Duration);
            if ((next.Hints & flag) != 0)
                return time;
            next = next.NextStates?.Length == 1 ? next.NextStates[0] : null;
        }
        return DateTime.MaxValue;
    }

    internal void Start(IReadOnlyList<StateMachineBuilder.PhaseDef> declared)
    {
        this.phases = declared;
        this.Started = true;
        if (declared.Count != 0)
            this.TransitionToPhase(0);
    }

    /// <summary>One frame: phases advance while their transitions hold, then the state walk moves on as far as it goes.</summary>
    internal void Update()
    {
        for (var guard = 0; guard < 16 && this.ActivePhase is { } phase; ++guard)
        {
            if (phase.Transition is not { } transition || !transition())
                break;
            if (this.ActivePhaseIndex == this.phases.Count - 1)
            {
                // the last phase's end is the fight's; a death end is the boss's lifetime, which the module manager has
                if (!phase.EndsOnDeath)
                    this.Finished = true;
                break;
            }
            this.TransitionToPhase(this.ActivePhaseIndex + 1);
        }

        for (var guard = 0; guard < 64 && this.ActiveState is { } state; ++guard)
        {
            var index = state.Raw.Update?.Invoke(this.TimeSinceTransition) ?? -1;
            if (state.NextStates is not { } next || index < 0 || index >= next.Length || next[index] is not { } target)
                break;
            this.TransitionToState(target);
        }
    }

    private void TransitionToPhase(int index)
    {
        if (this.ActivePhase is { } old)
        {
            this.TransitionToState(null);
            old.Exit?.Invoke();
            module.ClearComponents(c => !c.KeepOnPhaseChange);
        }

        this.ActivePhaseIndex = index;
        this.PhaseEnteredAt = module.World.CurrentTime;
        if (this.ActivePhase is { } entered)
        {
            entered.Enter?.Invoke();
            this.TransitionToState(entered.InitialState);
        }
    }

    private void TransitionToState(StateMachineBuilder.State? next)
    {
        this.ActiveState?.Exit?.Invoke();
        this.ActiveState = next;
        this.LastTransition = module.World.CurrentTime;
        next?.Enter?.Invoke();
    }

    /// <summary>What a phase's beginning means. Recorded, not acted on.</summary>
    [Flags]
    public enum PhaseHint
    {
        None = 0,

        /// <summary>The phase opens with the boss untargetable, so uptime advice does not apply yet.</summary>
        StartWithDowntime = 1 << 0,
    }

    /// <summary>
    /// What a state's ending means: BossmodReborn's <c>StateMachine.StateHint</c>. Read only by
    /// <see cref="NextTransitionWithFlag"/>.
    /// </summary>
    [Flags]
    public enum StateHint
    {
        None = 0,
        GroupWithNext = 1 << 0,
        BossCastStart = 1 << 1,
        BossCastEnd = 1 << 2,
        Tankbuster = 1 << 3,
        Raidwide = 1 << 4,
        Knockback = 1 << 5,
        DowntimeStart = 1 << 6,
        DowntimeEnd = 1 << 7,
        PositioningStart = 1 << 8,
        PositioningEnd = 1 << 9,
        VulnerableStart = 1 << 10,
        VulnerableEnd = 1 << 11,
    }
}
