using System;
using System.Collections.Generic;
using Godot;

namespace TakobiAI.FSM;

/// <summary>
/// An enum-driven finite state machine. Each state has enter, update and exit callbacks,
/// a minimum duration and a cooldown. States are connected by transitions that are polled
/// every update or triggered by events.
/// </summary>
/// <remarks>
/// <para>
/// <b>Update order:</b> advance timers, run the current state's update callback, process queued events,
/// then evaluate polled transitions. At most one transition fires per update.
/// </para>
/// <para>
/// <b>When a transition can fire:</b> the machine is not <see cref="Locked"/>, the current state's minimum
/// duration (or the transition's override) has passed, and the target state is off cooldown.
/// Transitions never fire into the current state; use <see cref="ChangeState"/> or <see cref="Restart"/> for that.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var sm = new TakobiFSM&lt;PlayerState&gt;();
///
/// sm.AddState(PlayerState.Idle).OnEnter(PlayIdle);
/// sm.AddState(PlayerState.Run).OnUpdate(dt => Move(dt));
/// sm.AddState(PlayerState.Dead).OnEnter(Die);
///
/// sm.AddTransition(PlayerState.Idle, PlayerState.Run).When(() => moveInput != Vector2.Zero);
/// sm.AddTransition(PlayerState.Run, PlayerState.Idle).When(() => moveInput == Vector2.Zero);
/// sm.AddGlobalTransition(PlayerState.Dead).When(() => hp &lt;= 0).SetPriority(10);
///
/// sm.SetInitialState(PlayerState.Idle);
///
/// // _Process or _PhysicsProcess:
/// sm.Update(delta);
/// </code>
/// </example>
/// <typeparam name="T">The enum type that identifies states.</typeparam>
public partial class TakobiFSM<T> where T : Enum
{
    /// <summary>Handler for <see cref="StateChanged"/>.</summary>
    /// <param name="previous">The state that was exited.</param>
    /// <param name="current">The state that was entered.</param>
    public delegate void StateChangedEventHandler(T previous, T current);

    /// <summary>
    /// Raised after every state change, once the new state's Enter has run.
    /// Not raised for the initial state, but raised when a state restarts into itself.
    /// </summary>
    public event StateChangedEventHandler StateChanged;

    /// <summary>The active state, or <see langword="null"/> before <see cref="SetInitialState"/> or after <see cref="Disable"/>.</summary>
    public TakobiState<T> CurrentState { get; private set; }

    /// <summary>The state before the current one, or <see langword="null"/> if nothing has changed yet.</summary>
    public TakobiState<T> PreviousState { get; private set; }

    /// <summary>Seconds spent in the current state. Reset on every state change.</summary>
    public double StateElapsed { get; set; }

    /// <summary>Seconds this machine has been updated. Reset by <see cref="Disable"/>. Used for cooldowns.</summary>
    public double TotalElapsed { get; private set; }

    private readonly Dictionary<T, TakobiState<T>> states = new(EqualityComparer<T>.Default);

    private readonly Queue<StringName> pendingEvents = new();
    private readonly List<TakobiTransition<T>> transitions = [];

    /// <summary>
    /// When <see langword="true"/>, transitions and <see cref="TryChangeState"/> are refused and
    /// <see cref="TriggerEvent"/> ignores events. The current state keeps updating, and
    /// <see cref="ChangeState"/> and <see cref="Restart"/> still work. Locking discards queued events.
    /// </summary>
    public bool Locked
    {
        get => locked;
        set
        {
            locked = value;

            if (value)
                pendingEvents.Clear();
        }
    }

    /// <summary>
    /// When <see langword="true"/>, <see cref="Update"/> does nothing and <see cref="TriggerEvent"/> ignores events.
    /// Events queued before the pause are kept.
    /// </summary>
    public bool Paused { get; set; }

    private bool locked;

    private int transitionCounter;
    private int lastTransitionCount;
    private int stateChangeCount;

    private TakobiState<T> initialState;

    #region States

    /// <summary>
    /// Sets the initial state and enters it, which starts the machine. Can only be called once.
    /// </summary>
    /// <remarks>
    /// Call this after adding states and transitions. <see cref="StateChanged"/> is not raised.
    /// This state is also where <see cref="Restart"/> returns to.
    /// </remarks>
    /// <param name="id">The id of a registered state.</param>
    public void SetInitialState(T id)
    {
        if (initialState is not null)
        {
            GD.PushWarning("initial state already set.");
            return;
        }

        if (!states.TryGetValue(id, out var state))
        {
            GD.PushError($"state with id '{id}' doesn't exist.");
            return;
        }

        initialState = state;

        transitions.Sort(TakobiTransition<T>.Compare);
        SetState(id);
    }

    /// <summary>
    /// Registers a state and returns it for configuration.
    /// If the id is already registered, a warning is pushed and the existing state is returned.
    /// </summary>
    /// <param name="id">The id of the new state.</param>
    /// <returns>The new or existing state.</returns>
    public TakobiState<T> AddState(T id)
    {
        if (states.TryGetValue(id, out var value))
        {
            GD.PushWarning($"state with id '{id}' exists already.");
            return value;
        }

        var newState = new TakobiState<T>(id);
        states[id] = newState;

        return newState;
    }

    /// <summary>
    /// Switches to <paramref name="target"/>, running the old state's Exit and the new state's Enter.
    /// Passing the current state restarts it.
    /// </summary>
    /// <remarks>
    /// Ignores <see cref="Locked"/>, cooldowns and minimum durations; use <see cref="TryChangeState"/> to respect them.
    /// Calling this from an Enter or Exit callback is rejected with an error. Trigger an event or set a flag
    /// there and let a transition handle it instead.
    /// </remarks>
    /// <param name="target">The id of the state to switch to.</param>
    public void ChangeState(T target)
    {
        SetState(target);
    }

    /// <summary>
    /// Switches to <paramref name="target"/> only if <see cref="CanChangeState"/> allows it.
    /// </summary>
    /// <param name="target">The id of the state to switch to.</param>
    /// <returns><see langword="true"/> if the state changed.</returns>
    public bool TryChangeState(T target)
    {
        if (!CanChangeState(target))
            return false;

        SetState(target);
        return true;
    }

    private bool switching;

    private void SetState(T id)
    {
        if (switching)
        {
            GD.PushError($"can't change to state '{id}' from inside an Enter or Exit callback.");
            return;
        }

        if (!states.TryGetValue(id, out var next))
        {
            GD.PushError($"state with id '{id}' doesn't exist.");
            return;
        }

        var previous = CurrentState;

        switching = true;

        try
        {
            if (previous is not null)
            {
                previous.InvokeExit();
                previous.CapturedElapsed = TotalElapsed;
            }

            pendingEvents.Clear();

            PreviousState = previous;

            StateElapsed = 0.0;
            stateChangeCount++;

            CurrentState = next;
            CurrentState.InvokeEnter();
        }
        finally
        {
            switching = false;
        }

        if (previous is not null)
            StateChanged?.Invoke(previous.Id, CurrentState.Id);
    }

    private bool CanEnter(TakobiState<T> target, double minTime)
    {
        return !Locked && StateElapsed >= minTime && !target.IsOnCooldown(TotalElapsed);
    }

    #endregion

    #region Transitions

    /// <summary>
    /// Adds a transition from <paramref name="from"/> to <paramref name="to"/> and returns it for configuration.
    /// </summary>
    /// <remarks>
    /// Set its condition with <see cref="TakobiTransition{T}.When"/> or <see cref="TakobiTransition{T}.OnEvent"/>.
    /// A transition from a state to itself never fires, so a warning is pushed.
    /// </remarks>
    /// <param name="from">The state the transition leaves.</param>
    /// <param name="to">The state the transition enters.</param>
    /// <returns>The new transition.</returns>
    /// <exception cref="ArgumentException">Either id is not a registered state. Add states first.</exception>
    public TakobiTransition<T> AddTransition(T from, T to)
    {
        if (!states.ContainsKey(from) || !states.ContainsKey(to))
            throw new ArgumentException($"Invalid state id in AddTransition({from}, {to})");

        if (EqualityComparer<T>.Default.Equals(from, to))
            GD.PushWarning($"AddTransition({from}, {to}): self-transitions never fire.");

        var transition = new TakobiTransition<T>(from, to, isGlobal: false) { InsertionIndex = transitionCounter++ };
        transitions.Add(transition);

        return transition;
    }

    /// <summary>
    /// Adds a transition into <paramref name="to"/> that can fire from any other state.
    /// </summary>
    /// <remarks>
    /// Good for rules like dying or being stunned. Narrow it with <see cref="TakobiTransition{T}.Exclude"/>
    /// or <see cref="TakobiTransition{T}.OnlyFrom"/>, and raise its <see cref="TakobiTransition{T}.SetPriority"/>
    /// if it should beat local transitions.
    /// </remarks>
    /// <param name="to">The state the transition enters.</param>
    /// <returns>The new transition.</returns>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not a registered state.</exception>
    public TakobiTransition<T> AddGlobalTransition(T to)
    {
        if (!states.ContainsKey(to))
            throw new ArgumentException($"Invalid state id in AddGlobalTransition({to})");

        var transition = new TakobiTransition<T>(default, to, isGlobal: true) { InsertionIndex = transitionCounter++ };
        transitions.Add(transition);

        return transition;
    }

    /// <summary>
    /// Adds a transition that fires after <paramref name="from"/> has been active for
    /// <paramref name="duration"/> seconds.
    /// </summary>
    /// <remarks>
    /// The duration is fixed when the transition is added. For a timeout that changes at runtime, use
    /// <see cref="AddTransition"/> with <see cref="TakobiTransition{T}.When"/> instead:
    /// <c>AddTransition(from, to).When(() =&gt; StateElapsed &gt;= attackTime)</c>.
    /// <para>
    /// Like any polled transition, it respects the lock, the state's minimum duration, cooldown and priority.
    /// Don't call <see cref="TakobiTransition{T}.When"/> on the result, because that replaces the timeout.
    /// Use <see cref="TakobiTransition{T}.IfOnly"/> for extra conditions.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// sm.AddTimeoutTransition(State.Stagger, State.Idle, 0.4);
    /// </code>
    /// </example>
    /// <param name="from">The state the transition leaves.</param>
    /// <param name="to">The state the transition enters.</param>
    /// <param name="duration">Seconds to spend in <paramref name="from"/> before the transition fires.</param>
    /// <returns>The new transition.</returns>
    /// <exception cref="ArgumentException">Either id is not a registered state.</exception>
    public TakobiTransition<T> AddTimeoutTransition(T from, T to, double duration)
    {
        return AddTransition(from, to).When(() => StateElapsed >= duration);
    }

    private bool EvaluateTransitions(StringName eventName = null)
    {
        var current = CurrentState;

        foreach (var transition in transitions)
        {
            if (transition.EventName != eventName)
                continue;

            if (transition.IsBlockedFor(current.Id))
                continue;

            double minTime = transition.MinDurationOverride < 0 ? current.MinDuration : transition.MinDurationOverride;

            if (!CanEnter(states[transition.To], minTime))
                continue;

            if (!transition.IsGuardMet())
                continue;

            if (!transition.IsConditionMet())
                continue;

            transition.ActionCallback?.Invoke();

            SetState(transition.To);
            return true;
        }

        return false;
    }

    #endregion

    #region Events

    /// <summary>
    /// Queues an event to be handled on the next <see cref="Update"/>.
    /// </summary>
    /// <remarks>
    /// An event fires at most one transition (the first applicable one) and is discarded if none applies.
    /// The queue is cleared on every state change. Events are ignored while <see cref="Locked"/> or
    /// <see cref="Paused"/>, or before the machine has started.
    /// </remarks>
    /// <param name="eventName">The name of the event.</param>
    public void TriggerEvent(StringName eventName)
    {
        if (Locked || Paused || CurrentState is null)
            return;

        pendingEvents.Enqueue(eventName);
    }

    #endregion

    #region Life Cycle

    /// <summary>
    /// Advances the machine. Call it every frame from <c>_Process</c> or <c>_PhysicsProcess</c>.
    /// Does nothing while paused or before the initial state is set.
    /// </summary>
    /// <remarks>
    /// If a callback changes the state, disables the machine or locks it, the rest of that update is skipped.
    /// </remarks>
    /// <param name="delta">Seconds since the last update.</param>
    public void Update(double delta)
    {
        if (CurrentState is null || Paused)
            return;

        if (lastTransitionCount != transitions.Count)
            transitions.Sort(TakobiTransition<T>.Compare);

        lastTransitionCount = transitions.Count;

        TotalElapsed += delta;
        StateElapsed += delta;

        int startCount = stateChangeCount;

        CurrentState.UpdateCallback?.Invoke(delta);

        if (CurrentState is null || stateChangeCount != startCount || Locked)
            return;

        while (pendingEvents.Count > 0)
        {
            if (EvaluateTransitions(pendingEvents.Dequeue()))
                return;
        }

        EvaluateTransitions();
    }

    /// <summary>
    /// Shuts the machine down: exits the current state and resets timers, cooldowns, queued events
    /// and the <see cref="Locked"/> and <see cref="Paused"/> flags.
    /// </summary>
    /// <remarks>
    /// States, transitions and the initial state are kept, so <see cref="Restart"/> starts the machine again.
    /// </remarks>
    public void Disable()
    {
        CurrentState?.InvokeExit();

        PreviousState = CurrentState = null;

        StateElapsed = TotalElapsed = 0.0;

        Locked = Paused = false;

        pendingEvents.Clear();

        foreach (var (_, state) in states)
            state.CapturedElapsed = double.NegativeInfinity;
    }

    /// <summary>
    /// Returns to the initial state, running Exit and Enter. Ignores <see cref="Locked"/>.
    /// </summary>
    /// <remarks>
    /// Keeps cooldowns, <see cref="TotalElapsed"/> and the lock and pause flags.
    /// On a disabled machine it starts it again without raising <see cref="StateChanged"/>.
    /// Pushes an error if <see cref="SetInitialState"/> was never called.
    /// </remarks>
    public void Restart()
    {
        if (!HasInitialState())
        {
            GD.PushError("call SetInitialState() first.");
            return;
        }
        ChangeState(initialState.Id);
    }

    #endregion

    #region Queries

    /// <summary>
    /// Returns <see langword="true"/> if <see cref="TryChangeState"/> would succeed right now.
    /// </summary>
    /// <remarks>
    /// Needs a started machine that is not <see cref="Locked"/>, the current state's minimum duration passed,
    /// and a registered target that is off cooldown and different from the current state.
    /// </remarks>
    /// <param name="target">The id of the target state.</param>
    public bool CanChangeState(T target)
    {
        return
            CurrentState is not null &&
            states.TryGetValue(target, out var next) &&
            CanEnter(next, CurrentState.MinDuration) &&
            !IsInState(target);
    }

    /// <summary>Gets the current state's id, or <c>default</c> if the machine has not started.</summary>
    public T GetCurrentId() => CurrentState is not null ? CurrentState.Id : default;

    /// <summary>Gets the previous state's id, or <c>default</c> if nothing has changed yet.</summary>
    public T GetPreviousId() => PreviousState is not null ? PreviousState.Id : default;

    /// <summary>Tries to get a registered state by id.</summary>
    /// <returns><see langword="true"/> if the state exists.</returns>
    public bool TryGetState(T id, out TakobiState<T> state) => states.TryGetValue(id, out state);

    /// <summary>Gets a registered state by id, or <see langword="null"/> if there is none.</summary>
    public TakobiState<T> GetStateOrNull(T id) => states.TryGetValue(id, out var state) ? state : null;

    /// <summary>Returns <see langword="true"/> if <paramref name="id"/> is the current state.</summary>
    public bool IsInState(T id) => CurrentState is not null && EqualityComparer<T>.Default.Equals(CurrentState.Id, id);

    /// <summary>Returns <see langword="true"/> if a state with <paramref name="id"/> is registered.</summary>
    public bool HasState(T id) => states.ContainsKey(id);

    /// <summary>Returns <see langword="true"/> if an initial state has been set.</summary>
    public bool HasInitialState() => initialState is not null;

    #endregion
}
