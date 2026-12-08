# TakobiAI

A behavior tree library for **Godot 4 / C#**, built on native Godot editor APIs

<img width="408" height="270" alt="image" src="https://github.com/user-attachments/assets/1346a2a2-3e93-42bd-8045-c0567aba70ea" />

## Features

- **Live Debugger** — a dockable panel (built on Godot's `EditorDebuggerPlugin`) that visualizes tick status and node state in real time while your game runs.

<img width="766" height="359" alt="image" src="https://github.com/user-attachments/assets/8a89bf1a-e1e2-4508-8519-0bc3dab7eb6d" />

- **Native profiling** — tree counts and per-tree tick times show up directly in Godot's built-in **Monitors** tab, alongside FPS and memory.

<img width="544" height="359" alt="image" src="https://github.com/user-attachments/assets/58d11ace-3a39-4628-80bb-6400b4739290" />

- **Custom inspectors** — method calls, signal emitters/awaiters, and Blackboard comparisons get dedicated dropdown editors instead of raw string fields.

- **Rich node library** — reactive and randomized composites (`ReactiveSequence`, `ReactiveSelector`, `Parallel`, `WeightedSelector` with `Weight`/`WeightFromBlackboard` decorators), plus a full set of decorators (`Cooldown`, `Retry`, `Timeout`, `Repeater`, and more) for controlling flow without extra scripting.
- **Blackboard binding via `$key`** — bind exported fields on any node to a Blackboard value with a `$` prefix.
- **SubTree composition** — nest and reuse whole trees as a single leaf, with optional Blackboard sharing and circular-reference protection.
- **Hierarchical State Machine (`TakobiHSM`)** — a lightweight, code-first, generic HSM with a fluent state/transition API and support for nested sub-machines, usable standalone or alongside your behavior trees.

- **Finite State Machine (`TakobiFSM`)** — a lightweight, code-first, generic FSM with a fluent state/transition API, usable standalone or alongside your behavior trees.

```csharp
private enum State { Idle, Run, Attack }

private readonly TakobiFSM<State> fsm = new();

public override void _Ready()
{
	fsm.AddState(State.Idle).OnEnter(() => GD.Print("Idle"));
	fsm.AddState(State.Run).OnEnter(() => GD.Print("Run"));
	fsm.AddState(State.Attack).OnEnter(() => GD.Print("Attack"));

	fsm.AddTransition(State.Idle, State.Run).When(() => Velocity.Length() > 0);
	fsm.AddTransition(State.Run, State.Idle).When(() => Velocity.Length() == 0);

	// fired by fsm.TriggerEvent("attack"), returns to Idle after 0.4 seconds
	fsm.AddGlobalTransition(State.Attack).OnEvent("attack");
	fsm.AddTimeoutTransition(State.Attack, State.Idle, 0.4);

	fsm.SetInitialState(State.Idle); // enters Idle and starts the machine
}

public override void _PhysicsProcess(double delta) => fsm.Update(delta);
```

- **Zero-allocation tick path** — argument resolution is cached ahead of time, so ticking a tree doesn't generate garbage every frame.

# Installation

1. [Download Latest Release](https://github.com/AhmedGD1/takobi_ai/releases/tag/v1.1.0)
2. Unpack the `addons/takobi_ai` folder into your `/addons` folder within the Godot project
3. Enable this addon within the Godot settings: `Project > Project Settings > Plugins`
4. Move `script_templates` into your project folder.

## License

MIT
