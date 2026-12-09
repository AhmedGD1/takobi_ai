using Godot;

namespace TakobiAI;

[Tool, GlobalClass]
public abstract partial class BTNode : Node
{
    public bool IsRunning { get; private set; }

    protected abstract Status OnTick(BTContext ctx);

    protected virtual void OnEnter(BTContext ctx) { }
    protected virtual void OnExit(BTContext ctx, Status status) { }
    protected virtual void OnAbort(BTContext ctx) { }
    
    public virtual float GetWeight(BTContext ctx) => 0f;

    public Status LastStatus { get; private set; } = Status.Failure;
    public int TickCount { get; private set; }

#if DEBUG
    internal static int CurrentTickStamp { get; private set; }
    private static bool inDebugTick;

    internal int LastTickStamp { get; private set; } = -1;

    internal int LastAbortStamp { get; private set; } = -1;

    internal static void BeginDebugTick()
    {
        CurrentTickStamp++;
        inDebugTick = true;
    }

    internal static void EndDebugTick() => inDebugTick = false;
#endif

    public Status Tick(BTContext ctx)
    {
        if (!IsRunning)
        {
            IsRunning = true;
            OnEnter(ctx);
        }

        Status status = OnTick(ctx);

        LastStatus = status;
        TickCount++;
#if DEBUG
        LastTickStamp = CurrentTickStamp;
#endif

        if (status != Status.Running)
        {
            IsRunning = false;
            OnExit(ctx, status);
        }

        return status;
    }

    public void Abort(BTContext ctx)
    {
        if (!IsRunning)
            return;

        IsRunning = false;
#if DEBUG
        LastAbortStamp = inDebugTick ? CurrentTickStamp : CurrentTickStamp + 1;
#endif
        
        OnAbort(ctx);
        OnExit(ctx, Status.Failure);
    }
}
