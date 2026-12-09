# TakobiFSM — Finite State Machine

`TakobiFSM<T>` is an enum-driven finite state machine for Godot 4 (C#). States have Enter / Update / Exit callbacks, a minimum duration and a re-entry cooldown. Transitions are polled or event-driven, evaluated by priority, and can be global.

It is a plain C# class, not a `Node`. You own it, configure it once, and call `Update(delta)` from `_Process` or `_PhysicsProcess`.

```csharp
using TakobiAI.FSM;
```

## Contents

- [Quick start](#quick-start)
- [Core concepts](#core-concepts)
- [States](#states)
- [Transitions](#transitions)
- [Events](#events)
- [Controlling the machine](#controlling-the-machine)
- [Update order](#update-order)
- [Behavior notes](#behavior-notes)
- [Full example](#full-example)
- [API reference](#api-reference)

---

## Quick start

```csharp
public enum PlayerState { Idle, Run, Dead }

var sm = new TakobiFSM<PlayerState>();

sm.AddState(PlayerState.Idle).OnEnter(PlayIdle);
sm.AddState(PlayerState.Run).OnUpdate(dt => Move(dt));
sm.AddState(PlayerState.Dead).OnEnter(Die);

sm.AddTransition(PlayerState.Idle, PlayerState.Run).When(() => moveInput != Vector2.Zero);
sm.AddTransition(PlayerState.Run, PlayerState.Idle).When(() => moveInput == Vector2.Zero);
sm.AddGlobalTransition(PlayerState.Dead).When(() => hp <= 0).SetPriority(10);

sm.SetInitialState(PlayerState.Idle);   // enters Idle and starts the machine

// _Process or _PhysicsProcess:
sm.Update(delta);
```

Setup order matters:

1. `AddState` for every state.
2. `AddTransition` / `AddGlobalTransition` / `AddTimeoutTransition` (these throw `ArgumentException` if a state isn't registered yet).
3. `SetInitialState` last. It enters the state immediately.

---

## Core concepts

| Concept | Meaning |
|---|---|
| **State** | One value of your enum, with callbacks, `MinDuration` and `Cooldown`. |
| **Transition** | A rule for leaving one state for another. Local (`from → to`) or global (any state → `to`). |
| **Polled transition** | No event set. Evaluated every update; fires when its condition returns `true`. |
| **Event-driven transition** | Listens for a named event. Evaluated only when that event is processed. |
| **Lock** | Stops transitions and events but lets the current state keep updating. |
| **Pause** | Makes `Update` do nothing: no timers, no update callbacks, no transitions. |

At most **one transition fires per update**.

---

## States

Add a state with `AddState`. It returns the state for fluent configuration.

```csharp
sm.AddState(PlayerState.Dash)
  .OnEnter(StartDash)
  .OnUpdate(dt => MoveDash(dt))
  .OnExit(EndDash)
  .SetMinDuration(0.2)
  .SetCooldown(1.5);
```

Adding an id twice pushes a warning and returns the existing state.

### Callbacks

`OnEnter`, `OnUpdate` and `OnExit` are **multicast**: every call adds a subscriber, and subscribers run in the order they were added.

- `OnUpdate(Action<double>)` receives the delta time. It runs every update while the state is active, after the timers advance and before transitions are evaluated.
- `OnEnter` / `OnExit` must not change this machine's state. `ChangeState` and `Restart` called during a state change are rejected with an error. Set a flag or trigger an event (from Enter) and let a transition handle it.

### Minimum duration

`SetMinDuration(seconds)` is how long the state must have been active before the machine can leave it. Until then, transitions and `TryChangeState` are refused. Useful for letting an animation or effect play out.

A single transition can bypass it with [`OverrideMinDuration`](#transition-options). `ChangeState` and `Restart` ignore it.

### Cooldown

`SetCooldown(seconds)` is how long after **leaving** the state before it can be entered again.

- It applies to transitions and `TryChangeState`.
- `ChangeState` and `Restart` ignore it.
- A state that has never been left is always enterable.
- `double.PositiveInfinity` makes a state that, once left, transitions can't enter again until the machine is disabled.

Cooldowns are measured in the machine's `TotalElapsed`, which only advances while the machine is being updated.

---

## Transitions

```csharp
sm.AddTransition(State.Idle, State.Run).When(() => moveInput != Vector2.Zero);
sm.AddTransition(State.Run, State.Jump).OnEvent("jump").IfOnly(() => IsOnFloor());
sm.AddGlobalTransition(State.Dead).When(() => hp <= 0).SetPriority(10);
sm.AddTimeoutTransition(State.Attack, State.Idle, 0.4);
```

### Kinds

| Method | Meaning |
|---|---|
| `AddTransition(from, to)` | Local transition. Only considered while the machine is in `from`. |
| `AddGlobalTransition(to)` | Can fire from any state. Narrow it with `Exclude` or `OnlyFrom`. |
| `AddTimeoutTransition(from, to, seconds)` | Polled transition that fires once `from` has been active for `seconds`. |

A transition **never fires into the state the machine is already in**. Self-transitions are ignored (and `AddTransition(a, a)` pushes a warning). To deliberately restart a state, use `ChangeState`.

### Polled vs. event-driven

- **Polled** (no `OnEvent`): evaluated every update. Fires when `When` returns `true`. A polled transition with no condition **never fires**.
- **Event-driven** (`OnEvent`): evaluated only when that event is processed. Fires if `When` passes, or immediately if no `When` is set. It is never polled.

To react to the same situation both ways, add two transitions.

### Transition options

| Method | Effect |
|---|---|
| `When(Func<bool>)` | The condition. Replaces any earlier condition. |
| `IfOnly(Func<bool>)` | A guard checked before `When`. A failing guard just skips this transition, so others for the same event still get a chance. Replaces any earlier guard. |
| `OnEvent(StringName)` | Makes the transition event-driven. |
| `Callback(Action)` | Runs when the transition fires, **before** the source state's Exit and the target state's Enter. |
| `OverrideMinDuration(seconds)` | Replaces the source state's `MinDuration` for this transition only. `0` ignores it. |
| `SetPriority(int)` | Higher values are evaluated first. Default `0`; negatives run after the default. |
| `Exclude(params T[])` | Global only. Never fires from these states. |
| `OnlyFrom(params T[])` | Global only. Fires only from these states. If used with `Exclude`, a state must pass both. |

`Exclude` and `OnlyFrom` on a local transition push a warning and do nothing.

### Timeouts

The duration passed to `AddTimeoutTransition` is fixed when the transition is added. For a value that changes at runtime, write the condition yourself:

```csharp
sm.AddTransition(State.Attack, State.Idle).When(() => sm.StateElapsed >= attackTime);
```

The timeout *is* the transition's condition, so calling `When` on the result replaces it. Use `IfOnly` for extra requirements.

### What is checked, and in what order

For each transition, in priority order:

1. It applies to the current state (local `From` matches, or global and allowed), and doesn't target the current state.
2. The machine is not locked, the minimum duration has passed (the transition's override, else the state's `MinDuration`), and the target is off cooldown.
3. `IfOnly` passes.
4. `When` passes (or, for an event-driven transition with no `When`, the event is enough).

The first transition that passes fires. Order is **priority descending, then insertion order**.

> **Set priorities while building the machine.** Transitions are sorted by `SetInitialState`, on the first `Update`, and whenever the transition count has changed. A priority changed after the first update is not picked up until the count changes.

---

## Events

```csharp
sm.AddTransition(State.Run, State.Jump).OnEvent("jump").IfOnly(IsOnFloor);

// somewhere else:
sm.TriggerEvent("jump");
```

`TriggerEvent` queues the event. It is processed during `Update`, after the state's update callbacks, so an event triggered from an update callback is handled in that same update.

- Each event fires **at most one** transition: the first applicable one listening for it.
- An event nobody can act on is **discarded**. It is not buffered until a transition becomes possible.
- Events are **ignored** if the machine is `Locked`, `Paused`, or not started.
- Locking discards events already queued.
- The queue is cleared on every state change, so events don't leak into a later state. Events triggered from an Enter callback or a `StateChanged` handler are kept for the next update. Events triggered from an Exit or transition callback during a change are discarded.

---

## Controlling the machine

### Changing state by hand

| Method | Respects lock? | Respects `MinDuration`? | Respects cooldown? |
|---|---|---|---|
| `ChangeState(target)` | No | No | No |
| `TryChangeState(target)` | Yes | Yes | Yes |
| `Restart()` | No | No | No |

- `ChangeState(current)` restarts the current state (Exit then Enter).
- `CanChangeState(target)` is `true` when the machine is started and unlocked, the current state's minimum duration has passed, and the target is registered, off cooldown and different from the current state.

### Lock

`Locked = true` stops transitions: they can't fire, `TryChangeState` returns `false`, `TriggerEvent` ignores events, and queued events are discarded. The current state **keeps updating**. `ChangeState` and `Restart` still work.

### Pause

`Paused = true` makes `Update` do nothing. `TriggerEvent` ignores events, but events queued before the pause are kept. `ChangeState` still works.

### Disable and Restart

- `Disable()` runs the current state's Exit, then clears the current and previous state, timers, cooldowns, pending events, and the `Locked` and `Paused` flags. States, transitions and the initial state are kept.
- `Restart()` returns to the initial state (Exit then Enter). It keeps cooldowns, `TotalElapsed` and the lock/pause flags. On a disabled machine it starts the machine again. It pushes an error if `SetInitialState` was never called.

### `StateChanged`

```csharp
sm.StateChanged += (previous, current) => GD.Print($"{previous} -> {current}");
```

Raised after every state change, once the new state's Enter has run. It is **not** raised for the initial state or when a disabled machine starts again, but it **is** raised when a state restarts into itself.

---

## Update order

Each `Update(delta)` call does the following. If the machine is paused or not started, it does nothing.

1. Re-sorts transitions if the transition count changed.
2. Advances `TotalElapsed` and `StateElapsed`.
3. Runs the current state's update callbacks.
4. Stops here if those callbacks changed the state, disabled the machine or locked it.
5. Processes pending events one at a time. If one fires a transition, the update ends.
6. Evaluates polled transitions.

**Priority orders transitions within step 5 or step 6, not across them.** An event transition that fires ends the update before any polled transition is checked, whatever the priorities.

---

## Behavior notes

- **Global transitions respect the current state's `MinDuration` and the target's cooldown.** Add `.OverrideMinDuration(0)` to a death transition so it isn't delayed.
- **Pausing from an update callback takes effect on the next update.** Transitions are still evaluated in the current one.
- **`GetCurrentId()` returns `default(T)` before the machine starts**, which looks like your first enum member. Use `CurrentState is not null` or `IsInState` when that matters.
- **Don't change state or disable the machine from a transition's `Callback`.** The transition's own change still happens afterwards.
- **Don't call `TryChangeState` from Enter or Exit.** The change is rejected, but the method can still return `true`.
- **Don't call `Disable()` from Enter or Exit.** From Exit it recurses until the stack overflows. From Enter during a state change it can throw a `NullReferenceException`.
- **Exit callbacks run by `Disable()` aren't protected against state changes.** Don't call `ChangeState` or `Restart` there either.

---

## Full example

A player with movement, a jump and a three-phase attack.

```csharp
using Godot;
using TakobiAI.FSM;

public enum PlayerState { Idle, Run, Jump, Windup, Swing, Recover, Dead }

public partial class Player : CharacterBody2D
{
    private readonly TakobiFSM<PlayerState> sm = new();

    private Vector2 moveInput;
    private int hp = 100;

    public override void _Ready()
    {
        sm.AddState(PlayerState.Idle);
        sm.AddState(PlayerState.Run).OnUpdate(Move);
        sm.AddState(PlayerState.Jump).SetMinDuration(0.1).OnEnter(StartJump);
        sm.AddState(PlayerState.Windup);
        sm.AddState(PlayerState.Swing).OnEnter(EnableHitbox).OnExit(DisableHitbox);
        sm.AddState(PlayerState.Recover);
        sm.AddState(PlayerState.Dead).OnEnter(Die);

        // movement
        sm.AddTransition(PlayerState.Idle, PlayerState.Run).When(() => moveInput != Vector2.Zero);
        sm.AddTransition(PlayerState.Run, PlayerState.Idle).When(() => moveInput == Vector2.Zero);

        // jump
        sm.AddGlobalTransition(PlayerState.Jump)
          .OnEvent("jump")
          .OnlyFrom(PlayerState.Idle, PlayerState.Run)
          .IfOnly(IsOnFloor);
        sm.AddTransition(PlayerState.Jump, PlayerState.Idle).When(IsOnFloor);

        // attack
        sm.AddGlobalTransition(PlayerState.Windup)
          .OnEvent("attack")
          .OnlyFrom(PlayerState.Idle, PlayerState.Run);
        sm.AddTimeoutTransition(PlayerState.Windup, PlayerState.Swing, 0.15);
        sm.AddTimeoutTransition(PlayerState.Swing, PlayerState.Recover, 0.20);
        sm.AddTimeoutTransition(PlayerState.Recover, PlayerState.Idle, 0.20);

        // death
        sm.AddGlobalTransition(PlayerState.Dead)
          .When(() => hp <= 0)
          .OverrideMinDuration(0)   // die immediately, even mid-jump
          .SetPriority(10);

        sm.StateChanged += (from, to) => GD.Print($"{from} -> {to}");
        sm.SetInitialState(PlayerState.Idle);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e.IsActionPressed("jump")) sm.TriggerEvent("jump");
        if (e.IsActionPressed("attack")) sm.TriggerEvent("attack");
    }

    public override void _PhysicsProcess(double delta)
    {
        moveInput = Input.GetVector("left", "right", "up", "down");
        sm.Update(delta);
    }

    private void Move(double dt) { /* ... */ }
    private void StartJump() { /* ... */ }
    private void EnableHitbox() { /* ... */ }
    private void DisableHitbox() { /* ... */ }
    private void Die() { /* ... */ }
}
```

If the player dies mid-swing, `Swing`'s Exit runs, so the hitbox is switched off.

---

## API reference

### `TakobiFSM<T>`

| Member | Description |
|---|---|
| `CurrentState` | The active `TakobiState<T>`, or `null` before `SetInitialState` or after `Disable`. |
| `PreviousState` | The state active before the current one, or `null` if there has been no change. |
| `StateElapsed` | Seconds in the current state. Reset on every state change. Settable, e.g. to restart a timeout. |
| `TotalElapsed` | Seconds this machine has been updated. Reset by `Disable`. Used for cooldowns. |
| `Locked` | Stops transitions and events; the current state keeps updating. |
| `Paused` | `Update` does nothing. |
| `StateChanged` | Event `(T previous, T current)`, raised after each state change. |
| `AddState(T)` | Registers a state; returns it for configuration. |
| `AddTransition(T from, T to)` | Adds a local transition. Throws `ArgumentException` for an unregistered state. |
| `AddGlobalTransition(T to)` | Adds a transition that can fire from any state. Throws for an unregistered state. |
| `AddTimeoutTransition(T from, T to, double duration)` | Polled transition that fires after `duration` seconds in `from`. |
| `SetInitialState(T)` | Enters the initial state and starts the machine. Later calls warn. |
| `Update(double delta)` | Advances the machine. |
| `TriggerEvent(StringName)` | Queues an event. |
| `ChangeState(T)` | Forces a state change; ignores lock, minimum duration and cooldown. |
| `TryChangeState(T)` | Changes state only if `CanChangeState` allows it. |
| `CanChangeState(T)` | Whether a change to the target is currently allowed. |
| `Restart()` | Returns to the initial state. |
| `Disable()` | Shuts the machine down and clears timers, cooldowns, events and flags. |
| `GetCurrentId()` / `GetPreviousId()` | Ids of the current/previous state, or `default`. |
| `TryGetState(T, out state)` / `GetStateOrNull(T)` | Looks up a registered state. |
| `IsInState(T)` | Whether the id is the current state. |
| `HasState(T)` / `HasInitialState()` | Registration checks. |

### `TakobiState<T>`

| Member | Description |
|---|---|
| `Id` | The state's enum id. |
| `OnEnter(Action)` / `OnUpdate(Action<double>)` / `OnExit(Action)` | Add a callback (multicast). |
| `EnterCallback` / `UpdateCallback` / `ExitCallback` | The combined delegates (read-only). |
| `SetMinDuration(double)` / `MinDuration` | Time the state must be active before it can be left. |
| `SetCooldown(double)` / `Cooldown` | Time after leaving before it can be entered again. |
| `IsOnCooldown(double totalElapsed)` | Whether the cooldown has not yet elapsed. |
| `CapturedElapsed` | The machine's `TotalElapsed` when this state was last exited (`-∞` if never). |

### `TakobiTransition<T>`

| Member | Description |
|---|---|
| `When`, `IfOnly`, `OnEvent`, `Callback` | Set the condition, guard, event and fire callback. |
| `OverrideMinDuration`, `SetPriority` | Per-transition minimum duration and priority. |
| `Exclude`, `OnlyFrom` | Global-only filters. |
| `IsGlobal`, `From`, `To`, `Priority`, `EventName`, `HasEvent`, `MinDurationOverride`, `InsertionIndex` | Describe the transition. |
| `Condition`, `Guard`, `ActionCallback` | The assigned delegates. |
| `IsBlockedFor(T)`, `IsConditionMet()`, `IsGuardMet()` | Evaluation helpers used by the machine. |
