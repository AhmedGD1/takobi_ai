using Godot;
using System;
using Array = Godot.Collections.Array;

namespace TakobiAI.Leaves;

[Tool, GlobalClass, Icon("uid://peochc6cenjp")]
public partial class SignalEmitter : BTAction
{
    #region Properties 

    [Export] 
    public Node Emitter 
    { 
        get;
        private set
        {
            if (field == value) return;

            field = value;
            NotifyPropertyListChanged();
            UpdateConfigurationWarnings();
        }
    }

    [Export]
    public StringName Signal 
    { 
        get;
        private set
        {
            field = value;
            UpdateConfigurationWarnings();
            NotifyPropertyListChanged();
        }
    }

    [Export]
    public Array Args
    {
        get;
        private set
        {
            field = value;
            argsCache = ArgsResolver.BuildCache(Args);
            UpdateConfigurationWarnings();
        }
    } = [];

    #endregion

    #region Fields

    private ArgInfo[] argsCache;
    private Variant[] resolvedArgs;

    #endregion

    public override void _Ready()
    {
        base._Ready(); // important
        argsCache = ArgsResolver.BuildCache(Args);
        resolvedArgs = new Variant[argsCache.Length];
    }

    #region Leaf Tick

    protected override Status OnTick(BTContext ctx)
    {
        if (Args.Count == 0)
            Emitter.EmitSignal(Signal);
        else
        {
            ArgsResolver.ResolveArgs(ctx, argsCache, resolvedArgs);
            Emitter.EmitSignal(Signal, resolvedArgs.AsSpan());
        }

        return Status.Success;
    }

    #endregion

    #region Configuration Warnings

    public override string[] _GetConfigurationWarnings()
    {
        if (Emitter is null)
            return ["Emitter is not assigned."];

        if (string.IsNullOrEmpty(Signal))
            return ["Signal is not assigned."];

        if (!Emitter.HasSignal(Signal))
            return [$"'{Emitter.Name}' does not have a signal named '{Signal}'."];

        return ArgsResolver.GetMismatchWarning("Signal", Signal, Emitter.GetSignalList(), Args);
    }

    #endregion
}
