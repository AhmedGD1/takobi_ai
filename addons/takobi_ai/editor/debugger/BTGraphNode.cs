#if TOOLS
using Godot;

namespace TakobiAI.Editor;

/// <summary>
/// One node of the debugger graph. Shows the node's icon and name, and colors itself by status:
/// it lights up when a state arrives and fades back to normal once the node goes idle.
/// </summary>
[Tool]
public partial class BTGraphNode : GraphNode
{
    public static readonly Color SuccessColor = new("4cae7d");
    public static readonly Color FailureColor = new("e5534b");
    public static readonly Color RunningColor = new("e3b341");
    public static readonly Color AbortedColor = new("9d7cd8");
    public static readonly Color IdleEdgeColor = new(1f, 1f, 1f, 0.22f);

    private const float FadeSeconds = 1.2f;

    private enum Display { Idle, Success, Failure, Running, Aborted }

    /// <summary>Index of this node in <see cref="BTTreeInfo.Nodes"/>.</summary>
    public int Index { get; private set; }

    public BTNodeKind Kind { get; private set; }

    /// <summary><see langword="true"/> while the node is reported as running.</summary>
    public bool IsRunning => display == Display.Running && !fading;

    /// <summary>Color the connection lines and ports of this node use right now.</summary>
    public Color CurrentColor { get; private set; } = IdleEdgeColor;

    private string nodeName;
    private Texture2D icon;
    private float minWidth;

    private Display display = Display.Idle;
    private float intensity;
    private bool fading;

    private Label statusLabel;
    private StyleBoxFlat panel, panelSelected, titlebar, titlebarSelected;
    private Color panelBg, panelBorder, panelSelectedBorder, titlebarBg;

    /// <summary>Call before adding the node to the tree.</summary>
    public void Setup(int index, BTNodeInfo info, Texture2D nodeIcon, float editorScale)
    {
        Index = index;
        Kind = info.Kind;
        nodeName = info.Name;
        icon = nodeIcon;
        minWidth = Mathf.Clamp(nodeName.Length * 8.5f + 56f, 140f, 280f) * editorScale;

        Name = $"n{index}";
    }

    public override void _Ready()
    {
        Title = nodeName;
        Draggable = false;
        Resizable = false;
        CustomMinimumSize = new Vector2(minWidth, 0);

        // Hide the close button some versions draw.
        AddThemeIconOverride("close", new ImageTexture());
        AddThemeColorOverride("close_color", Colors.Transparent);

        var titlebarBox = GetTitlebarHBox();
        var iconRect = new TextureRect
        {
            Texture = icon,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        titlebarBox.AddChild(iconRect);
        titlebarBox.MoveChild(iconRect, 0);

        statusLabel = new Label
        {
            Text = " ",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AddChild(statusLabel);

        panel = CopyStyle("panel");
        panelSelected = CopyStyle("panel_selected");
        titlebar = CopyStyle("titlebar");
        titlebarSelected = CopyStyle("titlebar_selected");

        panel.SetBorderWidthAll(2);
        panelSelected.SetBorderWidthAll(3);

        panelBg = panel.BgColor;
        panelBorder = panel.BorderColor;
        panelSelectedBorder = panelSelected.BorderColor;
        titlebarBg = titlebar.BgColor;

        AddThemeStyleboxOverride("panel", panel);
        AddThemeStyleboxOverride("panel_selected", panelSelected);
        AddThemeStyleboxOverride("titlebar", titlebar);
        AddThemeStyleboxOverride("titlebar_selected", titlebarSelected);

        ApplyVisuals();
    }

    /// <summary>Applies a state byte from the game (see <see cref="BTNodeState"/>).</summary>
    public void SetState(byte raw)
    {
        bool aborted = (raw & BTNodeState.Aborted) != 0;
        int status = raw & BTNodeState.StatusMask;

        Display next = status switch
        {
            BTNodeState.Running => Display.Running,
            _ when aborted => Display.Aborted,
            BTNodeState.Success => Display.Success,
            BTNodeState.Failure => Display.Failure,
            _ => Display.Idle
        };

        if (next == Display.Idle)
        {
            // The node stops being reported: let its last state fade out.
            if (display != Display.Idle)
                fading = true;
            return;
        }

        if (next == display && !fading && intensity >= 1f)
            return;

        display = next;
        fading = false;
        intensity = 1f;
        ApplyVisuals();
    }

    /// <summary>Advances the fade-out. Returns <see langword="true"/> if the node's look changed.</summary>
    public bool Fade(float delta)
    {
        if (!fading)
            return false;

        intensity = Mathf.Max(0f, intensity - delta / FadeSeconds);

        if (intensity <= 0f)
        {
            display = Display.Idle;
            fading = false;
        }

        ApplyVisuals();
        return true;
    }

    /// <summary>Forgets the current state without fading, e.g. after the tree was rebuilt.</summary>
    public void ResetState()
    {
        display = Display.Idle;
        fading = false;
        intensity = 0f;

        if (statusLabel is not null)
            ApplyVisuals();
    }

    private void ApplyVisuals()
    {
        if (panel is null)
            return;

        Color accent = display switch
        {
            Display.Success => SuccessColor,
            Display.Failure => FailureColor,
            Display.Running => RunningColor,
            Display.Aborted => AbortedColor,
            _ => IdleEdgeColor
        };

        float t = display == Display.Idle ? 0f : intensity;
        Color titleColor = accent.Darkened(0.4f);

        titlebar.BgColor = titlebarBg.Lerp(titleColor, t);
        titlebarSelected.BgColor = titlebar.BgColor;

        panel.BgColor = panelBg.Lerp(accent, t * 0.10f);
        panelSelected.BgColor = panel.BgColor;

        panel.BorderColor = panelBorder.Lerp(accent, t);
        titlebar.BorderColor = panel.BorderColor;

        panelSelected.BorderColor = panelSelectedBorder.Lerp(accent, t);
        titlebarSelected.BorderColor = panelSelected.BorderColor;

        CurrentColor = IdleEdgeColor.Lerp(accent, t);

        statusLabel.Text = t > 0.02f ? $"Status: {StatusText(display)}" : " ";
    }

    private static string StatusText(Display state) => state switch
    {
        Display.Success => "SUCCESS",
        Display.Failure => "FAILURE",
        Display.Running => "RUNNING",
        Display.Aborted => "ABORTED",
        _ => string.Empty
    };

    private StyleBoxFlat CopyStyle(string name) =>
        GetThemeStylebox(name)?.Duplicate() as StyleBoxFlat ?? new StyleBoxFlat();
}
#endif
