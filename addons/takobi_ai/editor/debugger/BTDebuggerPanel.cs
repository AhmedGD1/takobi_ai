#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GodotArray = Godot.Collections.Array;

namespace TakobiAI.Editor;

/// <summary>
/// The "Behavior Trees" tab of the debugger: a list of running trees, the selected tree as a live graph,
/// and an inspector for the selected node and the tree's blackboard.
/// </summary>
[Tool]
public partial class BTDebuggerPanel : PanelContainer
{
    private const double ChangeFlashSeconds = 1.2;

    private static readonly Color ValueColor = new("79c0ff");
    private static readonly Color ChangedColor = new("ffd166");
    private static readonly Color MutedColor = new("8b949e");
    private static readonly Color WarningColor = new("e3b341");

    /// <summary>Raised when the user asks to move the panel into its own window (or back).</summary>
    public event Action MakeFloatingRequested;

    public EditorDebuggerSession Session { get; set; }

    private readonly Dictionary<long, BTTreeInfo> trees = [];
    private readonly List<(TreeItem Item, double Since)> flashing = [];

    private long activeTreeId;
    private long selectedNodeId;
    private bool paused;
    private bool sessionRunning;

    private Label message;
    private HSplitContainer mainSplit;
    private VBoxContainer treesBox;
    private LineEdit treeFilter;
    private ItemList treeList;
    private BTGraphEdit graph;
    private Label stateLabel;
    private Button layoutButton;
    private Button pauseButton;
    private Label nodeTitle;
    private Tree nodeTree;
    private LineEdit blackboardFilter;
    private Label blackboardEmpty;
    private Tree blackboardTree;

    #region UI

    public override void _Ready()
    {
        BuildUi();
        UpdateVisibleContent();

        VisibilityChanged += SendState;
        SetProcess(false);
    }

    private void BuildUi()
    {
        float scale = EditorInterface.Singleton.GetEditorScale();

        message = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        message.AddThemeColorOverride("font_color", MutedColor);
        AddChild(message);

        mainSplit = new HSplitContainer();
        AddChild(mainSplit);

        // Left: running trees
        treesBox = new VBoxContainer { CustomMinimumSize = new Vector2(220 * scale, 0) };
        mainSplit.AddChild(treesBox);

        treeFilter = new LineEdit { PlaceholderText = "Filter trees…", ClearButtonEnabled = true };
        treeFilter.TextChanged += _ => RefreshTreeList();
        treesBox.AddChild(treeFilter);

        treeList = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        treeList.ItemSelected += OnTreeItemSelected;
        treesBox.AddChild(treeList);

        // Middle and right: graph and inspector
        var graphSplit = new HSplitContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        mainSplit.AddChild(graphSplit);

        graph = new BTGraphEdit { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        graph.NodeSelectedByIndex += OnGraphSelection;
        graphSplit.AddChild(graph);
        BuildGraphMenu();

        var inspector = new VSplitContainer { CustomMinimumSize = new Vector2(320 * scale, 0) };
        graphSplit.AddChild(inspector);

        BuildNodeInspector(inspector);
        BuildBlackboardInspector(inspector);
    }

    private void BuildGraphMenu()
    {
        var menu = graph.GetMenuHBox();

        var listButton = MenuButton("Back", "Show or hide the tree list");
        listButton.Pressed += () =>
        {
            treesBox.Visible = !treesBox.Visible;
            listButton.Icon = EditorIcon(treesBox.Visible ? "Back" : "Forward");
        };

        layoutButton = MenuButton("MoveDown", "Switch to horizontal layout");
        layoutButton.Pressed += () =>
        {
            graph.HorizontalLayout = !graph.HorizontalLayout;
            layoutButton.Icon = EditorIcon(graph.HorizontalLayout ? "MoveRight" : "MoveDown");
            layoutButton.TooltipText = graph.HorizontalLayout ? "Switch to vertical layout" : "Switch to horizontal layout";
        };

        var fitButton = MenuButton("CenterView", "Fit the whole tree in view");
        fitButton.Pressed += graph.FitToView;

        var refreshButton = MenuButton("Reload", "Reload the tree structure from the running game");
        refreshButton.Pressed += () =>
        {
            if (activeTreeId != 0)
                SendToGame(BTDebuggerProtocol.RefreshTree, [activeTreeId]);
        };

        pauseButton = MenuButton("Pause", "Freeze the view (the game keeps running)");
        pauseButton.ToggleMode = true;
        pauseButton.Toggled += OnPauseToggled;

        var floatButton = MenuButton("ExternalLink", "Move into its own window");
        floatButton.Pressed += () => MakeFloatingRequested?.Invoke();

        stateLabel = new Label();
        stateLabel.AddThemeColorOverride("font_color", WarningColor);

        foreach (Control control in new Control[] { listButton, layoutButton, fitButton, refreshButton, pauseButton, floatButton, stateLabel })
            menu.AddChild(control);

        menu.MoveChild(listButton, 0);
    }

    private void BuildNodeInspector(Control parent)
    {
        var box = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        parent.AddChild(box);

        nodeTitle = SectionTitle("Node");
        box.AddChild(nodeTitle);
        box.AddChild(new HSeparator());

        nodeTree = KeyValueTree();
        box.AddChild(nodeTree);
    }

    private void BuildBlackboardInspector(Control parent)
    {
        var box = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        parent.AddChild(box);

        box.AddChild(SectionTitle("Blackboard"));
        box.AddChild(new HSeparator());

        blackboardFilter = new LineEdit { PlaceholderText = "Filter keys…", ClearButtonEnabled = true };
        blackboardFilter.TextChanged += _ => ApplyBlackboardFilter();
        box.AddChild(blackboardFilter);

        blackboardEmpty = new Label
        {
            Text = "No blackboard data yet.",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        blackboardEmpty.AddThemeColorOverride("font_color", MutedColor);
        box.AddChild(blackboardEmpty);

        blackboardTree = KeyValueTree();
        blackboardTree.Visible = false;
        box.AddChild(blackboardTree);
    }

    private Label SectionTitle(string text)
    {
        var label = new Label { Text = text, ClipText = true };
        label.AddThemeFontOverride("font", GetThemeFont("bold", "EditorFonts"));
        label.AddThemeColorOverride("font_color", GetThemeColor("accent_color", "Editor"));
        return label;
    }

    private static Tree KeyValueTree()
    {
        var tree = new Tree
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            Columns = 2,
            HideRoot = true,
            AllowSearch = false,
            SelectMode = Tree.SelectModeEnum.Row
        };
        tree.AddThemeConstantOverride("draw_guides", 1);
        tree.SetColumnExpandRatio(0, 1);
        tree.SetColumnExpandRatio(1, 2);
        return tree;
    }

    private Button MenuButton(string icon, string tooltip) => new()
    {
        Flat = true,
        FocusMode = Control.FocusModeEnum.None,
        Icon = EditorIcon(icon),
        TooltipText = tooltip
    };

    private Texture2D EditorIcon(string name) =>
        GetThemeIcon(HasThemeIcon(name, "EditorIcons") ? name : "Node", "EditorIcons");

    private void UpdateVisibleContent()
    {
        bool show = sessionRunning && trees.Count > 0;

        mainSplit.Visible = show;
        message.Visible = !show;
        message.Text = sessionRunning ? "Waiting for a Behavior Tree to start…" : "Run Project for debugging";
    }

    #endregion

    #region Session

    public void OnSessionStarted()
    {
        ClearAll();
        sessionRunning = true;
        UpdateVisibleContent();
    }

    public void OnSessionStopped()
    {
        ClearAll();
        sessionRunning = false;
        UpdateVisibleContent();
    }

    private void ClearAll()
    {
        trees.Clear();
        flashing.Clear();
        activeTreeId = 0;
        selectedNodeId = 0;

        treeList.Clear();
        graph.ClearTree();
        stateLabel.Text = string.Empty;

        ClearInspector();
    }

    private void SendToGame(string name, GodotArray data)
    {
        if (Session is { } session && session.IsActive())
            session.SendMessage(BTDebuggerProtocol.Full(name), data);
    }

    /// <summary>Tells the game whether this tab is visible and which tree and node it wants data for.</summary>
    private void SendState()
    {
        SendToGame(BTDebuggerProtocol.Visibility, [IsVisibleInTree()]);

        if (activeTreeId == 0)
            return;

        SendToGame(BTDebuggerProtocol.ActivateTree, [activeTreeId]);
        SendToGame(BTDebuggerProtocol.SelectNode, [activeTreeId, selectedNodeId]);
    }

    #endregion

    #region Messages from the game

    public void RegisterTree(BTTreeInfo info)
    {
        if (!sessionRunning)
            sessionRunning = true;

        trees[info.Id] = info;
        UpdateVisibleContent();
        RefreshTreeList();

        if (activeTreeId == 0)
        {
            SelectTree(info.Id);
        }
        else if (info.Id == activeTreeId)
        {
            // Same tree sent again (after a reload): rebuild the graph and keep the selected node if it still exists.
            graph.SetTree(info, keepView: true);

            int index = Array.FindIndex(info.Nodes, n => n.Id == selectedNodeId);
            if (index >= 0)
            {
                graph.SelectNode(index);
            }
            else
            {
                selectedNodeId = 0;
                ClearNodeInspector();
            }

            SendState();
        }
    }

    public void UnregisterTree(long treeId)
    {
        if (!trees.Remove(treeId))
            return;

        UpdateVisibleContent();

        if (treeId != activeTreeId)
        {
            RefreshTreeList();
            return;
        }

        activeTreeId = 0;
        selectedNodeId = 0;
        graph.ClearTree();
        ClearInspector();
        stateLabel.Text = string.Empty;

        if (trees.Count > 0)
            SelectTree(trees.Keys.First());
        else
            RefreshTreeList();
    }

    public void OnTick(long treeId, byte[] states)
    {
        if (paused || treeId != activeTreeId)
            return;

        graph.ApplyStates(states);
    }

    public void OnTreeActive(long treeId, bool active)
    {
        if (treeId == activeTreeId)
            stateLabel.Text = active ? string.Empty : "Tree is inactive";
    }

    public void OnBlackboard(long treeId, BTBlackboardEntry[] entries)
    {
        if (paused || treeId != activeTreeId)
            return;

        blackboardEmpty.Visible = entries.Length == 0;
        blackboardTree.Visible = entries.Length > 0;

        var rows = entries.Select(e => (e.Key, e.Value, (string)e.IconName)).ToList();
        FillTree(blackboardTree, rows, flashChanges: true);
        ApplyBlackboardFilter();
    }

    public void OnNodeDetails(BTNodeDetails details)
    {
        if (paused || details.Id != selectedNodeId)
            return;

        var rows = new List<(string Key, string Value, string Icon)>();

        foreach (var row in details.Rows)
            rows.Add((row.Label, row.Value, null));

        foreach (var property in details.Properties)
            rows.Add((property.Label, property.Value, "MemberProperty"));

        FillTree(nodeTree, rows, flashChanges: false);
    }

    #endregion

    #region Selection

    private void RefreshTreeList()
    {
        string filter = treeFilter.Text.Trim();
        var icon = EditorIcon("Tree");
        int selectIndex = -1;

        treeList.Clear();

        foreach (var info in trees.Values)
        {
            string label = TreeLabel(info);

            bool matches = filter.Length == 0
                || label.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || info.Path.Contains(filter, StringComparison.OrdinalIgnoreCase);

            if (!matches)
                continue;

            int index = treeList.AddItem(label, icon);
            treeList.SetItemMetadata(index, info.Id);
            treeList.SetItemTooltip(index, info.Path);

            if (info.Id == activeTreeId)
                selectIndex = index;
        }

        if (selectIndex >= 0)
            treeList.Select(selectIndex);
    }

    /// <summary>"Enemy3/BehaviorTree": the last two parts of the path tell instances of the same scene apart.</summary>
    private static string TreeLabel(BTTreeInfo info)
    {
        var parts = info.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^2]}/{parts[^1]}" : info.Name;
    }

    private void OnTreeItemSelected(long index) => SelectTree(treeList.GetItemMetadata((int)index).AsInt64());

    private void SelectTree(long treeId)
    {
        if (!trees.TryGetValue(treeId, out var info))
            return;

        activeTreeId = treeId;
        selectedNodeId = 0;
        stateLabel.Text = string.Empty;

        graph.SetTree(info);
        ClearInspector();
        RefreshTreeList();
        SendState();
    }

    private void OnGraphSelection(int index)
    {
        if (!trees.TryGetValue(activeTreeId, out var info))
            return;

        if (index < 0 || index >= info.Nodes.Length)
        {
            selectedNodeId = 0;
            ClearNodeInspector();
        }
        else
        {
            selectedNodeId = info.Nodes[index].Id;
            nodeTitle.Text = info.Nodes[index].Name;
            nodeTree.Clear();
        }

        SendToGame(BTDebuggerProtocol.SelectNode, [activeTreeId, selectedNodeId]);
    }

    private void OnPauseToggled(bool pressed)
    {
        paused = pressed;
        pauseButton.Icon = EditorIcon(pressed ? "Play" : "Pause");
        pauseButton.TooltipText = pressed ? "Resume the view" : "Freeze the view (the game keeps running)";

        // Ask for fresh data so the view catches up when resumed.
        if (!pressed)
            SendState();
    }

    #endregion

    #region Inspector

    private void ClearInspector()
    {
        ClearNodeInspector();

        flashing.Clear();
        blackboardTree.Clear();
        blackboardTree.Visible = false;
        blackboardEmpty.Visible = true;
    }

    private void ClearNodeInspector()
    {
        nodeTitle.Text = "Node";
        nodeTree.Clear();
    }

    /// <summary>
    /// Shows <paramref name="rows"/> in a key/value tree. When the keys are unchanged the existing items are
    /// updated in place, so the scroll position and selection survive.
    /// </summary>
    private void FillTree(Tree tree, IReadOnlyList<(string Key, string Value, string Icon)> rows, bool flashChanges)
    {
        var items = new List<TreeItem>();
        var root = tree.GetRoot();

        if (root is not null)
        {
            foreach (var child in root.GetChildren())
                items.Add(child);
        }

        bool sameKeys = root is not null && items.Count == rows.Count;
        for (int i = 0; sameKeys && i < rows.Count; i++)
            sameKeys = items[i].GetText(0) == rows[i].Key;

        if (!sameKeys)
        {
            if (tree == blackboardTree)
                flashing.Clear();

            tree.Clear();
            root = tree.CreateItem();

            foreach (var (key, value, icon) in rows)
            {
                var item = tree.CreateItem(root);
                item.SetText(0, key);
                item.SetText(1, value);
                item.SetCustomColor(1, ValueColor);

                if (icon is not null)
                    item.SetIcon(0, EditorIcon(icon));
            }

            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (items[i].GetText(1) == rows[i].Value)
                continue;

            items[i].SetText(1, rows[i].Value);

            if (flashChanges)
                Flash(items[i]);
        }
    }

    private void Flash(TreeItem item)
    {
        flashing.RemoveAll(f => f.Item == item);
        flashing.Add((item, Time.GetTicksMsec() / 1000.0));

        item.SetCustomColor(1, ChangedColor);
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        double now = Time.GetTicksMsec() / 1000.0;

        for (int i = flashing.Count - 1; i >= 0; i--)
        {
            var (item, since) = flashing[i];

            if (!GodotObject.IsInstanceValid(item))
            {
                flashing.RemoveAt(i);
                continue;
            }

            double t = (now - since) / ChangeFlashSeconds;

            if (t >= 1.0)
            {
                item.SetCustomColor(1, ValueColor);
                flashing.RemoveAt(i);
            }
            else
            {
                item.SetCustomColor(1, ChangedColor.Lerp(ValueColor, (float)t));
            }
        }

        if (flashing.Count == 0)
            SetProcess(false);
    }

    private void ApplyBlackboardFilter()
    {
        var root = blackboardTree.GetRoot();
        if (root is null)
            return;

        string filter = blackboardFilter.Text.Trim();

        foreach (var item in root.GetChildren())
            item.Visible = filter.Length == 0 || item.GetText(0).Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    #endregion
}
#endif
