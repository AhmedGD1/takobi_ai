using Godot;

namespace TakobiAI.Demo;

[GlobalClass]
public partial class Enemy : CharacterBody2D
{
    // It's better to cache string names instead of allocating strings in runtime.
    private static readonly StringName HealthKey = "health";
    private static readonly StringName TargetKey = "target";

    /// <summary>
    /// Blackboard used in Enemy's behavior Tree
    /// </summary>
    [Export]
    private Blackboard blackboard;

    [Export]
    private Label healthLabel;

    private bool isDead;

    public override void _Ready()
    {
        // Search for player node.
        var player = GetTree().GetFirstNodeInGroup("Player") as CharacterBody2D;

        // Adds player to blackboard as "target".
        blackboard.SetValue(TargetKey, player);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (isDead)
        {
            Velocity = Vector2.Zero;
            return;
        }

        MoveAndSlide();
    }

    // Called by player script.
    public void ReceiveDamage(float amount)
    {
        var currentHealth = blackboard.GetValue<float>(HealthKey);

        blackboard.SetValue(HealthKey, Mathf.Max(currentHealth - amount, 0));
        healthLabel.Text = $"Enemy Health: {blackboard.GetValue<float>(HealthKey)}";
    }

    // Called by behavior tree.
    public void Die()
    {
        Modulate = Modulate with { A = 0.3f };
        isDead = true;
    }
}
