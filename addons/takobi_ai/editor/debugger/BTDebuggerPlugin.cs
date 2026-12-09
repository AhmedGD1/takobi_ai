#if TOOLS
using System.Linq;
using Godot;
using Godot.Collections;

namespace TakobiAI.Editor;

[Tool]
public partial class BTDebuggerPlugin : EditorDebuggerPlugin, ISerializationListener
{
    private sealed class SessionContext
    {
        public EditorDebuggerSession Session;
        public BTDebuggerPanel Panel;
        public Window Window;
    }

    private readonly System.Collections.Generic.Dictionary<int, SessionContext> sessions = [];

    private Godot.Collections.Array<int> sessionIds = [];

    public override bool _HasCapture(string capture) => capture == BTDebuggerProtocol.Prefix;

    public override void _SetupSession(int sessionId)
    {
        var session = GetSession(sessionId);
        var panel = new BTDebuggerPanel { Name = "Behavior Trees", Session = session };
        var context = new SessionContext { Session = session, Panel = panel };

        sessions[sessionId] = context;

        panel.MakeFloatingRequested += () => ToggleFloating(context);
        session.Started += panel.OnSessionStarted;
        session.Stopped += panel.OnSessionStopped;
        session.AddSessionTab(panel);

        if (!sessionIds.Contains(sessionId))
            sessionIds.Add(sessionId);

        if (session.IsActive())
            panel.OnSessionStarted();
    }

    public override bool _Capture(string message, Array data, int sessionId)
    {
        if (!sessions.TryGetValue(sessionId, out var context) || !GodotObject.IsInstanceValid(context.Panel))
            return false;

        var panel = context.Panel;
        string name = message[(BTDebuggerProtocol.Prefix.Length + 1)..];

        switch (name)
        {
            case BTDebuggerProtocol.RegisterTree:
                panel.RegisterTree(BTDebuggerWire.ParseTree(data[0].AsGodotDictionary()));
                return true;

            case BTDebuggerProtocol.UnregisterTree:
                panel.UnregisterTree(data[0].AsInt64());
                return true;

            case BTDebuggerProtocol.Tick:
                panel.OnTick(data[0].AsInt64(), data[1].AsByteArray());
                return true;

            case BTDebuggerProtocol.TreeActive:
                panel.OnTreeActive(data[0].AsInt64(), data[1].AsBool());
                return true;

            case BTDebuggerProtocol.Blackboard:
                panel.OnBlackboard(data[0].AsInt64(), BTDebuggerWire.ParseBlackboard(data[1].AsGodotArray()));
                return true;

            case BTDebuggerProtocol.NodeDetails:
                panel.OnNodeDetails(BTDebuggerWire.ParseDetails(data[0].AsGodotDictionary()));
                return true;

            default:
                return false;
        }
    }

    #region Assembly reload

    public void OnBeforeSerialize()
    {
        foreach (var context in sessions.Values)
        {
            var panel = context.Panel;

            if (IsInstanceValid(panel))
            {
                context.Session.Started -= panel.OnSessionStarted;
                context.Session.Stopped -= panel.OnSessionStopped;

                if (context.Window is null)
                    context.Session.RemoveSessionTab(panel);

                panel.GetParent()?.RemoveChild(panel);
                panel.QueueFree();
            }

            context.Window?.QueueFree();
        }

        sessions.Clear();
    }

    public void OnAfterDeserialize()
    {
        foreach (int id in sessionIds.ToArray())
            _SetupSession(id);
    }

    #endregion

    #region Floating window

    private static void ToggleFloating(SessionContext context)
    {
        if (context.Window is not null)
        {
            DockBack(context);
            return;
        }

        var panel = context.Panel;
        var baseControl = EditorInterface.Singleton.GetBaseControl();
        var border = Vector2.One * 4f * EditorInterface.Singleton.GetEditorScale();
        var size = new Vector2I((int)panel.Size.X, (int)panel.Size.Y);

        panel.GetParent()?.RemoveChild(panel);

        var background = new Panel();
        background.AddThemeStyleboxOverride("panel", baseControl.GetThemeStylebox("PanelForeground", "EditorStyles"));
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", (int)border.X);
        margin.AddThemeConstantOverride("margin_right", (int)border.X);
        margin.AddThemeConstantOverride("margin_top", (int)border.Y);
        margin.AddThemeConstantOverride("margin_bottom", (int)border.Y);
        margin.AddChild(panel);
        background.AddChild(margin);

        var window = new Window
        {
            Title = "Behavior Trees",
            WrapControls = true,
            MinSize = new Vector2I(600, 350),
            Size = size,
            Transient = true
        };
        window.AddChild(background);
        window.CloseRequested += () => DockBack(context);

        var origin = EditorInterface.Singleton.GetEditorMainScreen().GlobalPosition;
        window.Position = new Vector2I((int)origin.X, (int)origin.Y);

        baseControl.AddChild(window);
        context.Window = window;
    }

    private static void DockBack(SessionContext context)
    {
        var panel = context.Panel;

        if (IsInstanceValid(panel))
        {
            panel.GetParent()?.RemoveChild(panel);
            context.Session.AddSessionTab(panel);
        }

        context.Window?.QueueFree();
        context.Window = null;
    }

    #endregion
}
#endif
