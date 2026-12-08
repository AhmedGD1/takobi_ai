using System;
using Godot;

namespace TakobiAI.FSM;

/// <summary>
/// A single state of a <see cref="TakobiFSM{T}"/>, with enter, update and exit callbacks,
/// a minimum duration and a re-entry cooldown. Created through <see cref="TakobiFSM{T}.AddState"/>.
/// </summary>
/// <remarks>
/// Callbacks are multicast: every <see cref="OnEnter"/>, <see cref="OnUpdate"/> and <see cref="OnExit"/> call
/// adds a subscriber, and subscribers run in the order they were added.
/// </remarks>
/// <example>
/// <code>
/// sm.AddState(PlayerState.Dash)
///   .OnEnter(StartDash)
///   .OnUpdate(dt => MoveDash(dt))
///   .OnExit(EndDash)
///   .SetMinDuration(0.2)
///   .SetCooldown(1.5);
/// </code>
/// </example>
/// <typeparam name="T">The enum type that identifies states.</typeparam>
/// <param name="id">The id of this state.</param>
public sealed class TakobiState<T>(T id) where T : Enum
{
    /// <summary>The id of this state.</summary>
    public T Id { get; } = id;

    /// <summary>Invoked every update while this state is active. Subscribe via <see cref="OnUpdate"/>.</summary>
    public Action<double> UpdateCallback { get; private set; }

    /// <summary>Invoked when this state is entered. Subscribe via <see cref="OnEnter"/>.</summary>
    public Action EnterCallback { get; private set; }

    /// <summary>Invoked when this state is exited. Subscribe via <see cref="OnExit"/>.</summary>
    public Action ExitCallback { get; private set; }

    /// <summary>
    /// Minimum time in seconds this state must be active before the machine can leave it.
    /// Set via <see cref="SetMinDuration"/>.
    /// </summary>
    public double MinDuration { get; private set; }

    /// <summary>
    /// Time in seconds after leaving this state before it can be entered again by a transition
    /// or <see cref="TakobiFSM{T}.TryChangeState"/>. Set via <see cref="SetCooldown"/>.
    /// </summary>
    public double Cooldown { get; private set; }

    /// <summary>
    /// The machine's <see cref="TakobiFSM{T}.TotalElapsed"/> at the moment this state was last exited.
    /// Negative infinity if it has never been left. Used for cooldown evaluation.
    /// </summary>
    public double CapturedElapsed { get; internal set; } = double.NegativeInfinity;

    /// <summary>
    /// Adds a callback invoked every update while this state is active, after the machine
    /// advances its timers and before transitions are evaluated.
    /// </summary>
    /// <param name="action">The callback, receiving the delta time in seconds.</param>
    /// <returns>This state, for chaining.</returns>
    public TakobiState<T> OnUpdate(Action<double> action)
    {
        UpdateCallback += action;
        return this;
    }

    /// <summary>Adds a callback invoked when this state is entered.</summary>
    /// <remarks>Changing this machine's state from inside this callback is rejected with an error.</remarks>
    /// <param name="action">The callback to invoke.</param>
    /// <returns>This state, for chaining.</returns>
    public TakobiState<T> OnEnter(Action action)
    {
        EnterCallback += action;
        return this;
    }

    /// <summary>Adds a callback invoked when this state is exited.</summary>
    /// <remarks>Changing this machine's state from inside this callback is rejected with an error.</remarks>
    /// <param name="action">The callback to invoke.</param>
    /// <returns>This state, for chaining.</returns>
    public TakobiState<T> OnExit(Action action)
    {
        ExitCallback += action;
        return this;
    }

    /// <summary>
    /// Sets how long after leaving this state it cannot be entered again.
    /// A state that has never been left is always enterable.
    /// </summary>
    /// <remarks>
    /// The cooldown is measured from the moment the state is <b>exited</b>, not entered.
    /// It applies to transitions and <see cref="TakobiFSM{T}.TryChangeState"/>.
    /// <see cref="TakobiFSM{T}.ChangeState"/> and <see cref="TakobiFSM{T}.Restart"/> ignore it.
    /// Pass <see cref="double.PositiveInfinity"/> for a state that transitions can enter only once (until the machine is disabled).
    /// </remarks>
    /// <param name="duration">Cooldown in seconds. Negative values are clamped to zero.</param>
    /// <returns>This state, for chaining.</returns>
    public TakobiState<T> SetCooldown(double duration)
    {
        Cooldown = Mathf.Max(0.0, duration);
        return this;
    }

    /// <summary>
    /// Sets how long this state must be active before the machine can leave it.
    /// Until then, transitions and <see cref="TakobiFSM{T}.TryChangeState"/> are refused.
    /// </summary>
    /// <remarks>
    /// Useful for letting an animation or effect play out. Individual transitions can bypass it with
    /// <see cref="TakobiTransition{T}.OverrideMinDuration"/>.
    /// </remarks>
    /// <param name="duration">Minimum duration in seconds. Negative values are clamped to zero.</param>
    /// <returns>This state, for chaining.</returns>
    public TakobiState<T> SetMinDuration(double duration)
    {
        MinDuration = Mathf.Max(0.0, duration);
        return this;
    }

    internal void InvokeEnter() => EnterCallback?.Invoke();

    internal void InvokeExit() => ExitCallback?.Invoke();

    /// <summary>Returns <see langword="true"/> if this state's cooldown has not elapsed and it can't be entered.</summary>
    /// <param name="totalElapsed">The machine's current <see cref="TakobiFSM{T}.TotalElapsed"/>.</param>
    public bool IsOnCooldown(double totalElapsed)
    {
        if (double.IsNegativeInfinity(CapturedElapsed))
            return false;

        return totalElapsed < CapturedElapsed + Cooldown;
    }
}
