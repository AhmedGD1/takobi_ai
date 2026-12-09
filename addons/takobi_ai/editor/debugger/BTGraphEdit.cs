#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace TakobiAI.Editor;

/// <summary>
/// Draws a behavior tree as a node graph. Nodes light up by status, connection lines take the color of the
/// nodes they join, and running branches show moving dots, like Beehave's debugger.
/// </summary>
/// <remarks>
/// Connections are drawn by this control instead of GraphEdit's own connection system, so the graph needs no
/// slots or connection bookkeeping. Nodes are laid out with <see cref="BTLayoutNode"/> once their sizes are known.
/// </remarks>
[Tool]
public partial class BTGraphEdit : GraphEdit
{
    private const float FlowSpacing = 50f;
    private const float FlowSpeed = 140f;

    /// <summary>Raised when the selection changes. The argument is a node index, or -1 when nothing is selected.</summary>
    public event Action<int> NodeSelectedByIndex;

    /// <summary>Grow the tree left to right instead of top to bottom.</summary>
    public bool HorizontalLayout
    {
        get => horizontal;
        set
        {
            if (horizontal == value)
                return;

            horizontal = value;
            Rebuild(keepView: false);
        }
    }

    private readonly List<BTGraphNode> graphNodes = [];

    private BTTreeInfo tree;
    private bool horizontal;
    private float flowOffset;
    private int selectedIndex = -1;

    private int arrangeCountdown;
    private int fitCountdown;
    private bool fitAfterArrange;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(100, 300);
        ShowArrangeButton = false;
        MinimapEnabled = false;

        NodeSelected += OnNodeSelected;
        NodeDeselected += OnNodeDeselected;
    }

    #region Tree

    /// <summary>Shows <paramref name="info"/>. With <paramref name="keepView"/> the pan and zoom are left alone.</summary>
    public void SetTree(BTTreeInfo info, bool keepView = false)
    {
        tree = info;
        Rebuild(keepView);
    }

    public void ClearTree()
    {
        tree = null;
        Rebuild(keepView: true);
    }

    /// <summary>Applies one state byte per node index. Extra or missing bytes are ignored.</summary>
    public void ApplyStates(byte[] states)
    {
        int count = Math.Min(states.Length, graphNodes.Count);

        for (int i = 0; i < count; i++)
            graphNodes[i].SetState(states[i]);
    }

    public void SelectNode(int index)
    {
        for (int i = 0; i < graphNodes.Count; i++)
            graphNodes[i].Selected = i == index;
    }

    private void Rebuild(bool keepView)
    {
        foreach (var node in graphNodes)
        {
            RemoveChild(node);
            node.QueueFree();
        }

        graphNodes.Clear();
        selectedIndex = -1;

        if (tree is null)
            return;

        var icons = LoadClassIcons();
        float scale = EditorInterface.Singleton.GetEditorScale();

        for (int i = 0; i < tree.Nodes.Length; i++)
        {
            var info = tree.Nodes[i];

            var node = new BTGraphNode { Modulate = Colors.Transparent };
            node.Setup(i, info, ResolveIcon(info, icons), scale);

            AddChild(node);
            graphNodes.Add(node);
        }

        // Node sizes are only known after a couple of frames.
        arrangeCountdown = 3;
        fitAfterArrange = !keepView;
    }

    #endregion

    #region Layout

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
            return;

        float dt = (float)delta;

        if (arrangeCountdown > 0 && --arrangeCountdown == 0)
            Arrange();

        if (fitCountdown > 0)
        {
            ApplyFit();
            fitCountdown--;
        }

        foreach (var node in graphNodes)
            node.Fade(dt);

        flowOffset = (flowOffset + FlowSpeed * Zoom * dt) % Mathf.Max(1f, FlowSpacing * Zoom);
        QueueRedraw();
    }

    private void Arrange()
    {
        if (tree is null || graphNodes.Count == 0)
            return;

        float scale = EditorInterface.Singleton.GetEditorScale();
        var layout = new BTLayoutNode[graphNodes.Count];

        for (int i = 0; i < layout.Length; i++)
        {
            var node = graphNodes[i];
            node.Size = node.GetCombinedMinimumSize();

            layout[i] = new BTLayoutNode(20f * scale, 40f * scale) { Size = node.Size };
        }

        BTLayoutNode root = null;

        for (int i = 0; i < layout.Length; i++)
        {
            int parent = tree.Nodes[i].Parent;

            if (parent >= 0 && parent < i)
                layout[parent].AddChild(layout[i]);
            else
                root ??= layout[i];
        }

        root?.UpdatePositions(horizontal);

        for (int i = 0; i < layout.Length; i++)
        {
            graphNodes[i].PositionOffset = new Vector2(layout[i].X, layout[i].Y);
            graphNodes[i].Modulate = Colors.White;
        }

        if (fitAfterArrange)
        {
            fitAfterArrange = false;
            fitCountdown = 2;
        }
    }

    /// <summary>Zooms and pans so the whole tree is visible.</summary>
    public void FitToView() => fitCountdown = 2;

    private void ApplyFit()
    {
        if (graphNodes.Count == 0 || Size.X < 10 || Size.Y < 10)
            return;

        var first = graphNodes[0];
        var bounds = new Rect2(first.PositionOffset, first.Size);

        foreach (var node in graphNodes)
            bounds = bounds.Merge(new Rect2(node.PositionOffset, node.Size));

        const float Margin = 40f;
        float zoomX = (Size.X - Margin) / Mathf.Max(1f, bounds.Size.X);
        float zoomY = (Size.Y - Margin) / Mathf.Max(1f, bounds.Size.Y);

        Zoom = Mathf.Clamp(Mathf.Min(zoomX, zoomY), 0.3f, 1f);
        ScrollOffset = bounds.GetCenter() * Zoom - Size / 2f;
    }

    #endregion

    #region Drawing

    public override void _Draw()
    {
        if (tree is null || graphNodes.Count == 0)
            return;

        float zoom = Zoom;
        float lineWidth = Mathf.Max(2f, 4f * zoom);
        float dotRadius = Mathf.Max(3f, 6f * zoom);
        float spacing = Mathf.Max(1f, FlowSpacing * zoom);

        var hasChildren = new bool[graphNodes.Count];

        for (int i = 0; i < graphNodes.Count; i++)
        {
            int parent = tree.Nodes[i].Parent;
            if (parent < 0 || parent >= graphNodes.Count)
                continue;

            hasChildren[parent] = true;

            var from = graphNodes[parent];
            var to = graphNodes[i];

            var line = ElbowLine(OutputAnchor(from, zoom), InputAnchor(to, zoom));

            Color lineColor = from.CurrentColor.Lerp(to.CurrentColor, 0.5f);
            lineColor.A = Mathf.Max(lineColor.A, 0.25f);

            DrawPolyline(line, new Color(lineColor, 0.25f), lineWidth * 2.2f, true);
            DrawPolyline(line, lineColor, lineWidth, true);

            if (from.IsRunning && to.IsRunning)
                DrawFlow(line, spacing, dotRadius);
        }

        for (int i = 0; i < graphNodes.Count; i++)
        {
            var node = graphNodes[i];
            float radius = Mathf.Max(3f, 5f * zoom);

            // Half of each port is hidden behind its node, which gives the usual "bump" look.
            if (tree.Nodes[i].Parent >= 0)
                DrawPort(InputAnchor(node, zoom), radius, node.CurrentColor);

            if (hasChildren[i])
                DrawPort(OutputAnchor(node, zoom), radius, node.CurrentColor);
        }
    }

    private void DrawPort(Vector2 position, float radius, Color color)
    {
        DrawCircle(position, radius + 1.5f, new Color(0f, 0f, 0f, 0.5f));
        DrawCircle(position, radius, new Color(color, 1f));
    }

    private void DrawFlow(Vector2[] line, float spacing, float radius)
    {
        float length = 0f;
        for (int i = 1; i < line.Length; i++)
            length += line[i - 1].DistanceTo(line[i]);

        for (float distance = flowOffset; distance <= length; distance += spacing)
            DrawCircle(SampleAlong(line, distance), radius, BTGraphNode.RunningColor);
    }

    private static Vector2 SampleAlong(Vector2[] line, float distance)
    {
        for (int i = 1; i < line.Length; i++)
        {
            float segment = line[i - 1].DistanceTo(line[i]);

            if (distance <= segment)
                return segment <= 0f ? line[i] : line[i - 1].Lerp(line[i], distance / segment);

            distance -= segment;
        }

        return line[^1];
    }

    private Vector2[] ElbowLine(Vector2 from, Vector2 to)
    {
        Vector2 mid = ((from + to) / 2f).Round();

        if (horizontal)
            return [from, new Vector2(mid.X, from.Y), new Vector2(mid.X, to.Y), to];

        return [from, new Vector2(from.X, mid.Y), new Vector2(to.X, mid.Y), to];
    }

    // GraphEdit scales its children, so a node's Position is in screen space while its Size is not.
    private Vector2 InputAnchor(BTGraphNode node, float zoom) =>
        node.Position + (horizontal ? new Vector2(0, node.Size.Y / 2f) : new Vector2(node.Size.X / 2f, 0)) * zoom;

    private Vector2 OutputAnchor(BTGraphNode node, float zoom) =>
        node.Position + (horizontal ? new Vector2(node.Size.X, node.Size.Y / 2f) : new Vector2(node.Size.X / 2f, node.Size.Y)) * zoom;

    #endregion

    #region Icons

    private static Dictionary<string, string> LoadClassIcons()
    {
        var icons = new Dictionary<string, string>();

        foreach (var entry in ProjectSettings.GetGlobalClassList())
        {
            string icon = entry["icon"].AsString();

            if (!string.IsNullOrEmpty(icon))
                icons[entry["class"].AsString()] = icon;
        }

        return icons;
    }

    private Texture2D ResolveIcon(BTNodeInfo info, Dictionary<string, string> classIcons)
    {
        foreach (string typeName in info.TypeChain)
        {
            if (classIcons.TryGetValue(typeName, out string path) && ResourceLoader.Load(path) is Texture2D texture)
                return texture;
        }

        string fallback = info.Kind == BTNodeKind.Tree ? "Tree" : "Node";
        return GetThemeIcon(HasThemeIcon(fallback, "EditorIcons") ? fallback : "Node", "EditorIcons");
    }

    #endregion

    #region Selection

    private void OnNodeSelected(Node node)
    {
        if (node is not BTGraphNode graphNode)
            return;

        selectedIndex = graphNode.Index;
        NodeSelectedByIndex?.Invoke(selectedIndex);
    }

    private void OnNodeDeselected(Node node)
    {
        if (node is not BTGraphNode graphNode || graphNode.Index != selectedIndex)
            return;

        selectedIndex = -1;
        NodeSelectedByIndex?.Invoke(-1);
    }

    #endregion
}
#endif
