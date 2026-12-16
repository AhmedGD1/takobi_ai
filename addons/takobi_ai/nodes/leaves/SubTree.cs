using Godot;

namespace TakobiAI.Leaves;

[Tool, GlobalClass, Icon("uid://cfu162pmpo7mn")]
public partial class SubTree : BTAction
{
    private const int MAX_DEPTH = 16;

    [Export] public BehaviorTree Tree
    {
        get;
        private set
        {
            field?.SetSubTree(false, null);
            field = value;

            RebuildContext();
            field?.SetSubTree(true, childContext, this);

            UpdateConfigurationWarnings();
        }
    }

    [Export]
    public bool ShareBlackboard
    {
        get;
        set
        {
            field = value;
            RebuildContext();
            Tree?.SetSubTree(true, childContext, this);
        }
    } = true;

    private BTContext childContext;

    private void RebuildContext()
    {
        childContext = Tree is not null
            ? new BTContext(null, ShareBlackboard ? null : Tree.Blackboard)
            : null;
    }

    public override void _ExitTree()
    {   
        Tree?.SetSubTree(false, null);
    }

    protected override Status OnTick(BTContext ctx)
    {
        if (Tree is null)
        {
            GD.PushWarning($"[BT] {Name}: no subtree assigned.");
            return Status.Failure;
        }

        if (ctx.SubTreeDepth >= MAX_DEPTH)
        {
            GD.PushError($"[BT] {Name}: max subtree depth ({MAX_DEPTH}) exceeded. Possible circular reference.");
            return Status.Failure;
        }

        childContext.Agent = ctx.Agent;
        childContext.Blackboard = ShareBlackboard ? ctx.Blackboard : Tree.Blackboard;
        childContext.SubTreeDepth = ctx.SubTreeDepth + 1;
        childContext.Rng = ctx.Rng;

        return Tree.Tick(childContext);
    }

    protected override void OnAbort(BTContext ctx) => Tree?.Abort(childContext);

    public override string[] _GetConfigurationWarnings()
    {
        if (Tree is null)
            return ["SubTree has no BehaviorTree assigned."];

        Node current = this;
        while (current is not null)
        {
            if (current == Tree)
                return ["Circular reference: SubTree points to an ancestor BehaviorTree."];
            current = current.GetParent();
        }

        return [];
    }
}
