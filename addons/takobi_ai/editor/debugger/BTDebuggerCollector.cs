#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using TakobiAI.Composites;
using TakobiAI.Conditions;
using TakobiAI.Decorators;
using TakobiAI.Leaves;
using GodotArray = Godot.Collections.Array;
using GodotDict = Godot.Collections.Dictionary;

namespace TakobiAI.Editor;

/// <summary>
/// Game-side half of the Behavior Tree debugger.
/// </summary>
/// <remarks>
/// <para>
/// Every root <see cref="BehaviorTree"/> announces its structure once. After that only the tree the editor has
/// selected streams data, and only while the debugger tab is visible, so unselected trees cost nothing.
/// </para>
/// <para>
/// A selected tree sends one state byte per node (see <see cref="BTNodeState"/>), at most ~30 times a second and
/// only when something changed. A node keeps its last reported state until a later message says it is idle again.
/// States seen between two sends are merged, so a node that succeeds for a single tick is still reported.
/// The blackboard, node details and the tree's active flag are sent at 10 Hz and only when they change.
/// </para>
/// </remarks>
public static class BTDebuggerCollector
{
    private const ulong SendIntervalMs = 33;
    private const ulong HeartbeatMs = 100;
    private const int MaxSubTreeDepth = 16;
    private const int MaxPreviewLength = 160;

    private static readonly Dictionary<ulong, BehaviorTree> trees = [];
    private static readonly Dictionary<ulong, Structure> structures = [];

    private static bool hooked;
    private static bool editorVisible;
    private static ulong selectedNodeId;
    private static ulong lastHeartbeat;
    private static Selected selected;

    #region Registration

    public static void RegisterTree(BehaviorTree tree)
    {
        if (tree.IsSubTree || !EngineDebugger.IsActive())
            return;

        EnsureHooked();

        ulong id = tree.GetInstanceId();
        trees[id] = tree;
        structures[id] = BuildStructure(tree);

        SendStructure(id);
    }

    public static void UnregisterTree(BehaviorTree tree)
    {
        ulong id = tree.GetInstanceId();

        if (!trees.Remove(id))
            return;

        structures.Remove(id);

        if (selected is not null && selected.Id == id)
            selected = null;

        if (EngineDebugger.IsActive())
            EngineDebugger.SendMessage(BTDebuggerProtocol.Full(BTDebuggerProtocol.UnregisterTree), [(long)id]);
    }

    private static void SendStructure(ulong id)
    {
        if (!structures.TryGetValue(id, out var structure) || !trees.TryGetValue(id, out var tree))
            return;

        var data = new GodotDict
        {
            ["id"] = (long)id,
            ["name"] = tree.Name.ToString(),
            ["path"] = tree.GetPath().ToString(),
            ["nodes"] = structure.ToWire()
        };

        EngineDebugger.SendMessage(BTDebuggerProtocol.Full(BTDebuggerProtocol.RegisterTree), [data]);
    }

    #endregion

    #region Hooks

    private static void EnsureHooked()
    {
        if (hooked)
            return;

        hooked = true;

        if (!EngineDebugger.HasCapture(BTDebuggerProtocol.Prefix))
        {
            EngineDebugger.RegisterMessageCapture(
                BTDebuggerProtocol.Prefix,
                Callable.From<string, GodotArray, bool>(OnEditorMessage));
        }

        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += OnProcessFrame;
    }

    /// <summary>Called by <see cref="BehaviorTree"/> right after a root tick.</summary>
    public static void OnTreeTicked(BehaviorTree tree)
    {
        if (!editorVisible || selected is null || selected.Tree != tree)
            return;

        selected.Collect(BTNode.CurrentTickStamp);

        if (Time.GetTicksMsec() - selected.LastSendMs >= SendIntervalMs)
            selected.FlushStates();
    }

    private static void OnProcessFrame()
    {
        if (!EngineDebugger.IsActive())
            return;

        ulong now = Time.GetTicksMsec();
        if (now - lastHeartbeat < HeartbeatMs)
            return;

        lastHeartbeat = now;

        if (!editorVisible || selected is null)
            return;

        if (!GodotObject.IsInstanceValid(selected.Tree))
        {
            selected = null;
            return;
        }

        selected.Heartbeat(selectedNodeId);
    }

    private static bool OnEditorMessage(string message, GodotArray data)
    {
        switch (message)
        {
            case BTDebuggerProtocol.Visibility:
                editorVisible = data[0].AsBool();

                if (editorVisible && selected is not null)
                {
                    selected.Invalidate();
                    selected.Collect(BTNode.CurrentTickStamp);
                    selected.FlushStates();
                }

                return true;

            case BTDebuggerProtocol.ActivateTree:
                Activate((ulong)data[0].AsInt64());
                return true;

            case BTDebuggerProtocol.SelectNode:
                selectedNodeId = (ulong)data[1].AsInt64();
                selected?.InvalidateDetails();
                return true;

            case BTDebuggerProtocol.RefreshTree:
                Refresh((ulong)data[0].AsInt64());
                return true;

            default:
                return false;
        }
    }

    private static void Activate(ulong id)
    {
        if (!trees.TryGetValue(id, out var tree) || !GodotObject.IsInstanceValid(tree))
        {
            selected = null;
            return;
        }

        if (selected is null || selected.Id != id)
            selected = new Selected(tree, structures[id]);

        selected.Invalidate();

        selected.Collect(BTNode.CurrentTickStamp);
        selected.FlushStates();
    }

    private static void Refresh(ulong id)
    {
        if (!trees.TryGetValue(id, out var tree))
            return;

        structures[id] = BuildStructure(tree);
        SendStructure(id);

        if (selected is not null && selected.Id == id)
        {
            selected = new Selected(tree, structures[id]);
            selected.Collect(BTNode.CurrentTickStamp);
            selected.FlushStates();
        }
    }

    #endregion

    #region Structure

    private sealed class Entry
    {
        public Node Obj;
        public int Parent;

        /// <summary>For tree entries: the node whose state the tree shows (its root, or the hosting SubTree). Otherwise -1.</summary>
        public int Mirror = -1;

        public BTNodeKind Kind;
    }

    private sealed class Structure
    {
        public readonly List<Entry> Entries = [];

        public int Add(Node obj, int parent, BTNodeKind kind)
        {
            Entries.Add(new Entry { Obj = obj, Parent = parent, Kind = kind });
            return Entries.Count - 1;
        }

        public Entry Find(ulong id)
        {
            foreach (var e in Entries)
            {
                if (GodotObject.IsInstanceValid(e.Obj) && e.Obj.GetInstanceId() == id)
                    return e;
            }

            return null;
        }

        public GodotArray ToWire()
        {
            var array = new GodotArray();

            foreach (var e in Entries)
            {
                array.Add(new GodotArray
                {
                    (long)e.Obj.GetInstanceId(),
                    e.Parent,
                    e.Obj.Name.ToString(),
                    (int)e.Kind,
                    TypeChain(e.Obj)
                });
            }

            return array;
        }
    }

    private static Structure BuildStructure(BehaviorTree tree)
    {
        var structure = new Structure();
        AddTree(structure, tree, -1, 0, []);
        return structure;
    }

    private static void AddTree(Structure s, BehaviorTree tree, int parent, int depth, HashSet<BehaviorTree> path)
    {
        int index = s.Add(tree, parent, BTNodeKind.Tree);
        path.Add(tree);

        var root = tree.GetChildren().OfType<BTNode>().FirstOrDefault();
        int rootIndex = root is not null ? AddNode(s, root, index, depth, path) : -1;

        s.Entries[index].Mirror = parent >= 0 ? parent : rootIndex;

        path.Remove(tree);
    }

    private static int AddNode(Structure s, BTNode node, int parent, int depth, HashSet<BehaviorTree> path)
    {
        int index = s.Add(node, parent, KindOf(node));

        if (node is SubTree { Tree: { } sub } && depth < MaxSubTreeDepth && !path.Contains(sub))
            AddTree(s, sub, index, depth + 1, path);

        foreach (var child in ChildrenOf(node))
            AddNode(s, child, index, depth, path);

        return index;
    }

    /// <summary>Mirrors what the runtime ticks: a decorator only uses its first child.</summary>
    private static IEnumerable<BTNode> ChildrenOf(BTNode node)
    {
        var children = node.GetChildren().OfType<BTNode>();
        return node is BTDecorator ? children.Take(1) : children;
    }

    private static BTNodeKind KindOf(BTNode node) => node switch
    {
        SubTree => BTNodeKind.SubTree,
        BTComposite => BTNodeKind.Composite,
        BTDecorator => BTNodeKind.Decorator,
        BTCondition => BTNodeKind.Condition,
        _ => BTNodeKind.Action
    };

    private static string[] TypeChain(GodotObject obj)
    {
        var chain = new List<string>();

        for (var type = obj.GetType(); type is not null && type != typeof(Node); type = type.BaseType)
            chain.Add(type.Name);

        return [.. chain];
    }

    #endregion

    #region Selected tree

    private sealed class Selected
    {
        public readonly BehaviorTree Tree;
        public readonly ulong Id;
        public ulong LastSendMs;

        private readonly Structure structure;
        private readonly byte[] current;
        private readonly byte[] merged;
        private readonly byte[] lastSent;

        private bool sentStates;
        private bool? lastActive;
        private string lastBlackboard;
        private string lastDetails;

        public Selected(BehaviorTree tree, Structure structure)
        {
            Tree = tree;
            Id = tree.GetInstanceId();
            this.structure = structure;

            int count = structure.Entries.Count;
            current = new byte[count];
            merged = new byte[count];
            lastSent = new byte[count];
        }

        /// <summary>Forget what was sent, so the next flush or heartbeat resends everything.</summary>
        public void Invalidate()
        {
            sentStates = false;
            lastActive = null;
            lastBlackboard = null;
            lastDetails = null;
        }

        /// <summary>Forget only the node details, so they are resent on the next heartbeat.</summary>
        public void InvalidateDetails() => lastDetails = null;

        /// <summary>Reads every node's state for the tick identified by <paramref name="stamp"/> and merges it into the pending send.</summary>
        public void Collect(int stamp)
        {
            var entries = structure.Entries;

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                current[i] = e.Obj is BTNode node && GodotObject.IsInstanceValid(node) ? StateOf(node, stamp) : (byte)0;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.Kind == BTNodeKind.Tree)
                    current[i] = e.Mirror >= 0 ? current[e.Mirror] : (byte)0;
            }

            for (int i = 0; i < current.Length; i++)
            {
                byte state = current[i];

                if (state != 0)
                    merged[i] = state;
                else if ((merged[i] & BTNodeState.StatusMask) == BTNodeState.Running)
                    merged[i] = 0; // was running, ended without reporting a result
            }
        }

        public void FlushStates()
        {
            LastSendMs = Time.GetTicksMsec();

            bool unchanged = sentStates && merged.AsSpan().SequenceEqual(lastSent);

            if (!unchanged)
            {
                sentStates = true;
                merged.CopyTo(lastSent, 0);

                EngineDebugger.SendMessage(
                    BTDebuggerProtocol.Full(BTDebuggerProtocol.Tick),
                    [(long)Id, lastSent]);
            }

            // Start the next window empty. Running nodes are re-read on the next tick.
            System.Array.Clear(merged);
        }

        public void Heartbeat(ulong selectedNodeId)
        {
            bool active = Tree.Active;
            if (lastActive != active)
            {
                lastActive = active;
                EngineDebugger.SendMessage(
                    BTDebuggerProtocol.Full(BTDebuggerProtocol.TreeActive),
                    [(long)Id, active]);
            }

            SendBlackboard();

            if (selectedNodeId != 0)
                SendDetails(selectedNodeId);
        }

        private void SendBlackboard()
        {
            var blackboard = Tree.Blackboard;
            if (blackboard is null)
                return;

            var entries = new GodotArray();
            var signature = new StringBuilder();

            foreach (var kvp in blackboard.Data)
            {
                string key = kvp.Key.ToString();
                string value = Preview(kvp.Value);
                string icon = IconNameOf(kvp.Value.VariantType);

                entries.Add(new GodotArray { key, value, icon });
                signature.Append(key).Append('\u0001').Append(value).Append('\u0002');
            }

            string sig = signature.ToString();
            if (sig == lastBlackboard)
                return;

            lastBlackboard = sig;
            EngineDebugger.SendMessage(
                BTDebuggerProtocol.Full(BTDebuggerProtocol.Blackboard),
                [(long)Id, entries]);
        }

        private void SendDetails(ulong nodeId)
        {
            var entry = structure.Find(nodeId);
            if (entry is null)
                return;

            var data = BuildDetails(entry);
            string sig = data.ToString();

            if (sig == lastDetails)
                return;

            lastDetails = sig;
            EngineDebugger.SendMessage(BTDebuggerProtocol.Full(BTDebuggerProtocol.NodeDetails), [data]);
        }
    }

    private static byte StateOf(BTNode node, int stamp)
    {
        byte state = 0;

        if (node.IsRunning)
            state = BTNodeState.Running;
        else if (node.LastTickStamp == stamp && node.LastStatus != Status.Running)
            state = node.LastStatus == Status.Success ? BTNodeState.Success : BTNodeState.Failure;

        if (node.LastAbortStamp == stamp)
            state |= BTNodeState.Aborted;

        return state;
    }

    #endregion

    #region Details and previews

    private static GodotDict BuildDetails(Entry entry)
    {
        var obj = entry.Obj;
        var rows = new GodotArray
        {
            new GodotArray { "Type", obj.GetType().Name },
            new GodotArray { "Path", obj.GetPath().ToString() }
        };

        if (obj is BTNode node)
        {
            rows.Add(new GodotArray { "Status", node.IsRunning ? "Running" : node.LastStatus.ToString() });
            rows.Add(new GodotArray { "Ticks", node.TickCount.ToString() });
        }
        else if (obj is BehaviorTree tree)
        {
            rows.Add(new GodotArray { "Active", tree.Active.ToString() });
        }

        var props = new GodotArray();

        foreach (var prop in obj.GetPropertyList())
        {
            var usage = (PropertyUsageFlags)prop["usage"].AsInt64();

            // Exported script properties only.
            if (!usage.HasFlag(PropertyUsageFlags.ScriptVariable) || !usage.HasFlag(PropertyUsageFlags.Editor))
                continue;

            string name = prop["name"].AsString();
            Variant value = obj.Get(name);
            string text = Preview(value);

            if ((PropertyHint)prop["hint"].AsInt64() == PropertyHint.Enum && value.VariantType == Variant.Type.Int)
                text = EnumName(prop["hint_string"].AsString(), value.AsInt64()) ?? text;

            props.Add(new GodotArray { name, text });
        }

        return new GodotDict
        {
            ["id"] = (long)obj.GetInstanceId(),
            ["rows"] = rows,
            ["props"] = props
        };
    }

    /// <summary>Resolves an enum value to its name using the property's hint string (<c>"One:0,All:1"</c> or <c>"One,All"</c>).</summary>
    private static string EnumName(string hintString, long value)
    {
        long next = 0;

        foreach (string part in hintString.Split(','))
        {
            string name = part;
            int colon = part.LastIndexOf(':');

            if (colon >= 0 && long.TryParse(part[(colon + 1)..], out long explicitValue))
            {
                name = part[..colon];
                next = explicitValue;
            }

            if (next == value)
                return name;

            next++;
        }

        return null;
    }

    private static string Preview(Variant value)
    {
        string text = value.ToString().ReplaceLineEndings(" ");
        return text.Length > MaxPreviewLength ? text[..MaxPreviewLength] + "…" : text;
    }

    /// <summary>Name of the editor icon that stands for a value of this type.</summary>
    private static string IconNameOf(Variant.Type type) => type switch
    {
        Variant.Type.Bool => "bool",
        Variant.Type.Int => "int",
        Variant.Type.Float => "float",
        Variant.Type.String or Variant.Type.StringName => "String",
        Variant.Type.Nil => "Variant",
        _ => type.ToString()
    };

    #endregion
}
#endif
