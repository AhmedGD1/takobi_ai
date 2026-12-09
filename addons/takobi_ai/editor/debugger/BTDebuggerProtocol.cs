using Godot;
using Godot.Collections;

namespace TakobiAI.Editor;

/// <summary>
/// Message names, wire formats and shared types used by the running game (<c>BTDebuggerCollector</c>)
/// and the editor (<c>BTDebuggerPlugin</c> / <c>BTDebuggerPanel</c>).
/// </summary>
/// <remarks>
/// <para><b>Game to editor</b> (sent as <c>bt_debugger:&lt;name&gt;</c>):</para>
/// <list type="bullet">
/// <item><description><see cref="RegisterTree"/> <c>[Dictionary{id, name, path, nodes}]</c>, where nodes is a flat,
/// pre-order array of <c>[id, parentIndex, name, kind, typeChain]</c>. Indices in this array are used by every later message.</description></item>
/// <item><description><see cref="UnregisterTree"/> <c>[treeId]</c></description></item>
/// <item><description><see cref="Tick"/> <c>[treeId, PackedByteArray states]</c>, one <see cref="BTNodeState"/> byte per node index.</description></item>
/// <item><description><see cref="TreeActive"/> <c>[treeId, bool]</c></description></item>
/// <item><description><see cref="Blackboard"/> <c>[treeId, Array of [key, valuePreview, iconName]]</c></description></item>
/// <item><description><see cref="NodeDetails"/> <c>[Dictionary{id, rows, props}]</c>, where rows and props are arrays of <c>[label, value]</c>.</description></item>
/// </list>
/// <para><b>Editor to game</b> (the game receives the name without the prefix):</para>
/// <list type="bullet">
/// <item><description><see cref="Visibility"/> <c>[bool]</c>: the debugger tab is visible. Nothing is streamed while it is hidden.</description></item>
/// <item><description><see cref="ActivateTree"/> <c>[treeId]</c>: only this tree streams ticks.</description></item>
/// <item><description><see cref="SelectNode"/> <c>[treeId, nodeId]</c>: node whose details are streamed, or 0.</description></item>
/// <item><description><see cref="RefreshTree"/> <c>[treeId]</c>: rebuild and resend the tree structure.</description></item>
/// </list>
/// </remarks>
public static class BTDebuggerProtocol
{
    public const string Prefix = "bt_debugger";

    // Game -> editor
    public const string RegisterTree = "register_tree";
    public const string UnregisterTree = "unregister_tree";
    public const string Tick = "tick";
    public const string TreeActive = "tree_active";
    public const string Blackboard = "blackboard";
    public const string NodeDetails = "node_details";

    // Editor -> game
    public const string Visibility = "visibility";
    public const string ActivateTree = "activate_tree";
    public const string SelectNode = "select_node";
    public const string RefreshTree = "refresh_tree";

    /// <summary>Returns <paramref name="name"/> with the capture prefix, as it travels on the wire.</summary>
    public static string Full(string name) => $"{Prefix}:{name}";
}

public enum BTNodeKind
{
    Tree,
    Composite,
    Decorator,
    Condition,
    Action,
    SubTree
}

/// <summary>Per-node state byte sent with every tick message.</summary>
public static class BTNodeState
{
    /// <summary>Not ticked.</summary>
    public const byte Idle = 0;

    /// <summary>Equals <c>(byte)Status.Failure + 1</c>.</summary>
    public const byte Failure = 1;

    /// <summary>Equals <c>(byte)Status.Success + 1</c>.</summary>
    public const byte Success = 2;

    /// <summary>Equals <c>(byte)Status.Running + 1</c>.</summary>
    public const byte Running = 3;

    public const byte StatusMask = 3;

    /// <summary>Flag: the node was aborted (interrupted by a parent) during this tick.</summary>
    public const byte Aborted = 0x10;
}

public sealed class BTNodeInfo
{
    public long Id;
    public int Parent = -1;
    public string Name;
    public BTNodeKind Kind;

    /// <summary>C# type names, most derived first, e.g. <c>Sequence, BTComposite, BTNode</c>. Used to find icons.</summary>
    public string[] TypeChain = [];
}

public sealed class BTTreeInfo
{
    public long Id;
    public string Name;
    public string Path;
    public BTNodeInfo[] Nodes = [];
}

public readonly record struct BTBlackboardEntry(string Key, string Value, string IconName);

public readonly record struct BTDetailRow(string Label, string Value);

public sealed class BTNodeDetails
{
    public long Id;
    public BTDetailRow[] Rows = [];
    public BTDetailRow[] Properties = [];
}

/// <summary>Parses the messages sent by the game. Lives outside the editor-only code so both sides see the same format.</summary>
public static class BTDebuggerWire
{
    public static BTTreeInfo ParseTree(Dictionary data)
    {
        var nodeArray = data["nodes"].AsGodotArray();
        var nodes = new BTNodeInfo[nodeArray.Count];

        for (int i = 0; i < nodes.Length; i++)
        {
            var e = nodeArray[i].AsGodotArray();
            nodes[i] = new BTNodeInfo
            {
                Id = e[0].AsInt64(),
                Parent = e[1].AsInt32(),
                Name = e[2].AsString(),
                Kind = (BTNodeKind)e[3].AsInt32(),
                TypeChain = e[4].AsStringArray()
            };
        }

        return new BTTreeInfo
        {
            Id = data["id"].AsInt64(),
            Name = data["name"].AsString(),
            Path = data["path"].AsString(),
            Nodes = nodes
        };
    }

    public static BTBlackboardEntry[] ParseBlackboard(Array entries)
    {
        var result = new BTBlackboardEntry[entries.Count];

        for (int i = 0; i < result.Length; i++)
        {
            var e = entries[i].AsGodotArray();
            result[i] = new BTBlackboardEntry(e[0].AsString(), e[1].AsString(), e[2].AsString());
        }

        return result;
    }

    public static BTNodeDetails ParseDetails(Dictionary data) => new()
    {
        Id = data["id"].AsInt64(),
        Rows = ParseRows(data["rows"].AsGodotArray()),
        Properties = ParseRows(data["props"].AsGodotArray())
    };

    private static BTDetailRow[] ParseRows(Array rows)
    {
        var result = new BTDetailRow[rows.Count];

        for (int i = 0; i < result.Length; i++)
        {
            var r = rows[i].AsGodotArray();
            result[i] = new BTDetailRow(r[0].AsString(), r[1].AsString());
        }

        return result;
    }
}
