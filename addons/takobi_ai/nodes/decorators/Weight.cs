using Godot;
using Godot.Collections;

namespace TakobiAI.Decorators;

[Tool, GlobalClass, Icon("uid://c24vbxn7i5v7")]
public partial class Weight : BTDecorator
{
    public enum WeightSource { Constant, Blackboard }

    [Export] 
    public WeightSource Source
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            NotifyPropertyListChanged();
        }
    } = WeightSource.Constant;

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] 
    public float Amount { get; set; } = 50f;

    [Export(PropertyHint.PlaceholderText, "key name")]
    public StringName BlackboardKey { get; set; } = "";

    public override float GetWeight(BTContext ctx)
    {
        return Source != WeightSource.Constant
            ? ctx.Blackboard.GetValue<float>(BlackboardKey)
            : Amount;
    }

    protected override Status OnTick(BTContext ctx) => Child?.Tick(ctx) ?? Status.Failure;

    public override void _ValidateProperty(Dictionary property)
    {
        string name = property["name"].AsStringName();

        if (name == nameof(BlackboardKey) && Source == WeightSource.Constant)
            property["usage"] = (int)PropertyUsageFlags.None;

        if (name == nameof(Amount) && Source == WeightSource.Blackboard)
            property["usage"] = (int)PropertyUsageFlags.None;
    }
}
