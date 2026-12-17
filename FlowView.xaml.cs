using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Flows;
using Agmen.Hosting;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Agmen;

/// <summary>
/// A session's Workflow tab: its steps as cards with the links between them, what the run is
/// doing and what it needs from the user, and beside the board the settings of the selected
/// step or link. Every edit counts at once; a step's session picks it up at its next pass.
/// </summary>
public partial class FlowView : UserControl
{
    // The gadgets are in FlowView.Gadgets.cs.
    private const double CardWidth = 220, CardHeight = 102;

    private static readonly Brush CardFill = Frozen(0xFF1E1E29), CardLine = Frozen(0xFF3A3A4C), Chosen = Frozen(0xFFB18CFF);
    private static readonly Brush Bright = Frozen(0xFFECECF1), Dim = Frozen(0xFF9A9AAC), Faint = Frozen(0xFF6C6C80), DarkText = Frozen(0xFF15151C);
    private static readonly Brush Busy = Frozen(0xFFE5A50A), Good = Frozen(0xFF5CCB8A), Bad = Frozen(0xFFF07C7C), Needs = Frozen(0xFFFF9F5A), Help = Frozen(0xFF8A7AC0);

    private WorkspaceWindow _ws = null!;
    private HostedTab? _host;
    private string? _node, _link, _gadget;
    private string _drawn = "", _liveDrawn = "", _needsDrawn = "", _edited = "";
    private Guid? _taskOfRun;
    private bool _filling;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, string> _comments = new();

    // Dragging a card, or a new link from a card's port.
    private FlowNode? _moving, _linkingFrom;
    private Point _grab;
    private bool _moved;
    private Path? _newLink;

    public FlowView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        Scroller.SizeChanged += (_, _) => { if (Flow is not null && _moving is null && _linkingFrom is null) Draw(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
    }

    internal void Attach(WorkspaceWindow ws)
    {
        _ws = ws;
        ws.FlowChanged += id => { if (IsVisible && _host?.Id == id) Refresh(); };
    }

    private FlowState? Flow => _host is { } h ? _ws.FlowOf(h.Id) : null;
    private FlowDefinition Def => Flow!.Definition;

    /// <summary>Show a session's workflow, or the choice of one to start from.</summary>
    internal void Show(HostedTab host)
    {
        bool other = _host?.Id != host.Id;
        _host = host;
        if (other)
        {
            _node = _link = _gadget = null;
            _taskOfRun = null;
            _comments.Clear();
            TaskBox.Text = "";
            Scroller.ScrollToHome();
        }
        _drawn = _liveDrawn = _needsDrawn = _gadgetsDrawn = "";
        Inspect();
        Refresh();
    }

    internal void SelectNode(string? id)
    {
        (_node, _link, _gadget) = (id, null, null);
        InspectorScroll.ScrollToTop();
        Inspect();
        Refresh();
    }

    private void SelectLink(string id)
    {
        (_node, _link, _gadget) = (null, id, null);
        InspectorScroll.ScrollToTop();
        Inspect();
        Refresh();
    }

    // ------------------------------------------------------------ keeping it current

    private void Refresh()
    {
        if (_host is null) return;
        var flow = Flow;
        Editor.Visibility = flow is null ? Visibility.Collapsed : Visibility.Visible;
        Welcome.Visibility = flow is null ? Visibility.Visible : Visibility.Collapsed;
        if (flow is null)
        {
            if (WelcomeList.Children.Count == 0 || _drawn != "welcome") FillWelcome();
            _drawn = "welcome";
            return;
        }
        if (_node is not null && Def.Node(_node) is null || _link is not null && Def.Links.All(l => l.Id != _link)
            || _gadget is not null && Def.Gadget(_gadget) is null)
        {
            _node = _link = _gadget = null;
            Inspect();
        }
        // Someone else changed the selected step, such as the session itself with set_workflow.
        else if (!Inspector.IsKeyboardFocusWithin && Selected() != _edited) Inspect();

        if (NameBox.Text != Def.Name && !NameBox.IsKeyboardFocused)
        {
            _filling = true;
            NameBox.Text = Def.Name;
            _filling = false;
        }
        var board = Fingerprint();
        if (board != _drawn && _moving is null && _linkingFrom is null)
        {
            _drawn = board;
            Draw();
        }
        FillGadgets();
        FillRun();
        FillNeeds();
        FillLive();
    }

    /// <summary>The selected step or link as text, to tell whether it changed outside the inspector.</summary>
    private string Selected() => Flow is null ? ""
        : _node is not null && Def.Node(_node) is { } n ? Words(n)
        : _link is not null && Def.Links.FirstOrDefault(l => l.Id == _link) is { } k ? JsonSerializer.Serialize(k)
        : Def.Gadget(_gadget) is { } g ? JsonSerializer.Serialize(g) : "";

    /// <summary>A step without its place, which moves with the card and isn't in the inspector.</summary>
    private static string Words(FlowNode n)
    {
        var (x, y) = (n.X, n.Y);
        (n.X, n.Y) = (null, null);
        var text = JsonSerializer.Serialize(n);
        (n.X, n.Y) = (x, y);
        return text;
    }

    /// <summary>Everything the board shows, so it is redrawn only when something on it changed.</summary>
    private string Fingerprint()
    {
        var s = new StringBuilder($"{_node}|{_link}|");
        foreach (var n in Def.Nodes)
        {
            var (text, _) = StateOf(n);
            s.Append($"{n.Id};{n.Name};{n.Kind};{n.Agent};{n.X};{n.Y};{n.Fresh};{text};{Traits(n)};{string.Join(',', n.Helpers)};{_ws.NodeTab(_host!.Id, n.Id)?.Agent}|");
        }
        foreach (var l in Def.Links) s.Append($"{l.Id};{l.MaxPasses};{Flow!.Run?.Taken.GetValueOrDefault(l.Id)};{Flow.Run?.AtLimit.Contains(l.Id)}|");
        return s.ToString();
    }

    /// <summary>Where a step stands, in a few words, and the color of it.</summary>
    private (string Text, Brush Color) StateOf(FlowNode node)
    {
        var run = Flow?.Run;
        var n = run?.Nodes.GetValueOrDefault(node.Id);
        if (run is null || n is null || n.State == FlowNodeRun.Idle) return (Def.IsHelperOnly(node) ? "works when asked" : run is null ? "ready" : "not reached yet", Faint);
        var tab = _ws.NodeTab(_host!.Id, node.Id);
        switch (n.State)
        {
            case FlowNodeRun.Held: return ("waits: the run is paused", Dim);
            case FlowNodeRun.Asking: return ("waits for your decision", Needs);
            case FlowNodeRun.Attention: return ("needs you", Needs);
            case FlowNodeRun.Done:
                return n.Last?.Outcome switch { "pass" => ("✓ passed", Good), "fail" => ("↩ sent back", Bad), _ => ("✓ done", Good) };
        }
        var engine = new FlowEngine(Flow!);
        if (tab is null || tab.State is TabState.Pending or TabState.Starting) return ("starting…", Busy);
        if (tab.IsWaiting) return ("asks you something in its session", Needs);
        if (engine.WaitsForHelper(node.Id))
            return ($"waits for {string.Join(", ", Def.Nodes.Where(h => run.Nodes.GetValueOrDefault(h.Id) is { } r && (r.Request?.From == node.Id || r.Requests.Any(q => q.From == node.Id))).Select(h => h.Name))}", Busy);
        if (tab.IsBusy || RunningBelow(tab))
        {
            int minutes = (int)(DateTimeOffset.Now - (n.Since ?? DateTimeOffset.Now)).TotalMinutes;
            return (minutes < 1 ? "● working" : $"● working, {minutes} min", Busy);
        }
        if (tab.MessageNotSent) return ("its message wasn't sent: open it", Needs);
        if (tab.MessageUnderWay) return (tab.NeedsAttention ? "waits for you in its session" : "taking its work", tab.NeedsAttention ? Needs : Busy);
        return ("resting, not handed back yet", Dim);
    }

    private bool RunningBelow(HostedTab tab) => tab.BelowWorking + tab.BelowStarting > 0 || tab.HasBackgroundCommand;

    private static string Traits(FlowNode n)
    {
        if (!n.IsSession) return "you decide";
        var t = new List<string>();
        if (!n.Tools.Edit) t.Add("no edits");
        if (!n.Tools.Commands) t.Add("no commands");
        if (!n.Tools.Web) t.Add("no web");
        if (n.Tools.Servers is not null) t.Add(n.Tools.Servers.Count == 0 ? "no MCP" : $"{n.Tools.Servers.Count} MCP");
        return string.Join(" · ", t);
    }

    // ------------------------------------------------------------ the board

    private void Draw()
    {
        Board.Children.Clear();
        foreach (var n in Def.Nodes)
            foreach (var h in n.Helpers.Select(Def.Node).OfType<FlowNode>()) DrawHelp(n, h);
        foreach (var l in Def.Links)
            if (Def.Node(l.From) is { } from && Def.Node(l.To) is { } to) DrawLink(l, from, to);
        foreach (var n in Def.Nodes) DrawCard(n);
        // A little less than the room there is, so it scrolls only when the steps need it.
        Board.Width = Math.Max(Scroller.ActualWidth - 14, Def.Nodes.Select(n => n.X ?? 0).DefaultIfEmpty(0).Max() + CardWidth + 40);
        Board.Height = Math.Max(Scroller.ActualHeight - 14, Def.Nodes.Select(n => n.Y ?? 0).DefaultIfEmpty(0).Max() + CardHeight + 110);
    }

    private void DrawCard(FlowNode node)
    {
        var (state, color) = StateOf(node);
        var run = Flow!.Run?.Nodes.GetValueOrDefault(node.Id);
        var tab = _ws.NodeTab(_host!.Id, node.Id);

        var top = new DockPanel();
        if (node.IsSession)
        {
            var agent = new Button
            {
                Content = AgentProfiles.ShortName(node.AgentKind) + " ▾", Background = AgentProfiles.BadgeBrush(node.AgentKind), Foreground = DarkText,
                Style = (Style)FindResource("Btn"), FontSize = 10, FontWeight = FontWeights.SemiBold, Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(6, 0, 0, 0),
                ToolTip = $"{AgentProfiles.DisplayName(node.AgentKind)}. Click to give this step another agent.",
            };
            agent.Click += (s, _) => Open(AgentMenu(node), (UIElement)s);
            DockPanel.SetDock(agent, Dock.Right);
            top.Children.Add(agent);
        }
        top.Children.Add(Text((node.Kind switch { FlowNode.Gate => "◇ ", FlowNode.User => "⚑ ", _ => "" }) + node.Name, 13, Bright, bold: true, trim: true));

        var bottom = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom };
        if (tab is not null)
        {
            var open = new Button { Content = "Open ›", Style = (Style)FindResource("Quiet"), FontSize = 11, Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(4, 0, -4, 0), ToolTip = $"Show {tab.Title}'s session" };
            open.Click += (_, _) => OpenSession(node.Id);
            DockPanel.SetDock(open, Dock.Right);
            bottom.Children.Add(open);
        }
        var passes = run is { Passes: > 1 } ? $"pass {run.Passes}" : "";
        var switching = tab is not null && tab.Agent != node.AgentKind ? $"{AgentProfiles.ShortName(node.AgentKind)} from its next pass" : "";
        bottom.Children.Add(Text(string.Join(" · ", new[] { passes, switching, Traits(node) }.Where(t => t.Length > 0)), 10.5, Faint, trim: true));

        var grid = new Grid();
        grid.Children.Add(new StackPanel { Children = { top, Text(state, 11.5, color, margin: new Thickness(0, 7, 0, 0), trim: true) } });
        grid.Children.Add(bottom);

        bool chosen = node.Id == _node;
        var card = new Border
        {
            Width = CardWidth, Height = CardHeight, Background = CardFill, CornerRadius = new CornerRadius(node.Kind == FlowNode.Gate ? 18 : 8),
            BorderBrush = chosen ? Chosen : color == Needs || color == Busy ? color : CardLine, BorderThickness = new Thickness(chosen ? 2 : 1.2),
            Padding = new Thickness(node.Kind == FlowNode.Gate ? 14 : 11, 9, node.Kind == FlowNode.Gate ? 14 : 11, 8), Child = grid, Tag = node.Id, Cursor = Cursors.SizeAll,
            ToolTip = string.IsNullOrWhiteSpace(node.Instructions) ? null : Shorten(node.Instructions, 400),
        };
        ToolTipService.SetInitialShowDelay(card, 900);
        card.MouseLeftButtonDown += (_, e) => Grab(node, card, e);
        Put(card, node.X ?? 0, node.Y ?? 0);

        var port = new Ellipse
        {
            Width = 15, Height = 15, Fill = Frozen(0xFF2E2E3C), Stroke = chosen ? Chosen : Dim, StrokeThickness = 1.5, Cursor = Cursors.Cross,
            ToolTip = "Drag to another step to send this step's result there",
        };
        port.MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            _linkingFrom = node;
            _newLink = new Path { Stroke = Chosen, StrokeThickness = 2, StrokeDashArray = [4, 3], IsHitTestVisible = false };
            Board.Children.Add(_newLink);
            Board.CaptureMouse();
            e.Handled = true;
        };
        Put(port, (node.X ?? 0) + CardWidth - 7.5, (node.Y ?? 0) + CardHeight / 2 - 7.5);
    }

    private void DrawLink(FlowLink link, FlowNode from, FlowNode to)
    {
        bool chosen = link.Id == _link, limited = Flow!.Run?.AtLimit.Contains(link.Id) == true;
        int taken = Flow.Run?.Taken.GetValueOrDefault(link.Id) ?? 0;
        Brush color = chosen ? Chosen : limited ? Needs : link.When switch { FlowLink.Pass => Good, FlowLink.Fail => Bad, _ => taken > 0 ? Bright : Dim };
        var (figure, middle, tip, down) = Route(from, to);
        var line = new Path { Data = figure, Stroke = color, StrokeThickness = chosen ? 2.6 : taken > 0 ? 2.2 : 1.5, Opacity = taken > 0 || chosen || Flow.Run is null ? 1 : 0.7, IsHitTestVisible = false };
        // A wide invisible line over it is easier to click.
        var hit = new Path { Data = figure, Stroke = Brushes.Transparent, StrokeThickness = 14, Cursor = Cursors.Hand };
        var head = new Polygon
        {
            Fill = color, IsHitTestVisible = false,
            Points = down ? [new(tip.X, tip.Y), new(tip.X - 5, tip.Y + 9), new(tip.X + 5, tip.Y + 9)] : [new(tip.X, tip.Y), new(tip.X - 9, tip.Y - 5), new(tip.X - 9, tip.Y + 5)],
        };
        Board.Children.Add(line);
        Board.Children.Add(head);
        Board.Children.Add(hit);
        hit.MouseLeftButtonDown += Pick;

        var words = new[] { link.When == FlowLink.Always ? "" : link.When, link.MaxPasses is { } max ? $"{taken} of {max}" : "" }.Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return;
        var label = new Border
        {
            Background = Frozen(0xFF101016), BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 0, 7, 1), Cursor = Cursors.Hand, Child = Text(string.Join(" · ", words), 10.5, color),
            ToolTip = link.MaxPasses is null ? null : $"This run took it {taken} of at most {link.MaxPasses} times",
        };
        label.MouseLeftButtonDown += Pick;
        label.Measure(new System.Windows.Size(200, 40));
        Put(label, middle.X - label.DesiredSize.Width / 2, middle.Y - label.DesiredSize.Height / 2);

        void Pick(object sender, MouseButtonEventArgs e)
        {
            Focus();
            SelectLink(link.Id);
            e.Handled = true;
        }
    }

    /// <summary>A link's line: straight on to a later step, or under the cards back to an earlier one.</summary>
    private static (Geometry, Point Middle, Point Tip, bool Up) Route(FlowNode from, FlowNode to)
    {
        double fx = from.X ?? 0, fy = from.Y ?? 0, tx = to.X ?? 0, ty = to.Y ?? 0;
        Point a, b, c, d;
        bool back = tx < fx + CardWidth * 0.6;
        if (back)
        {
            a = new(fx + CardWidth / 2 + 12, fy + CardHeight);
            d = new(tx + CardWidth / 2 - 12, ty + CardHeight + 9);
            double sag = 60 + Math.Abs(fx - tx) * 0.08, low = Math.Max(a.Y, d.Y) + sag;
            (b, c) = (new(a.X, low), new(d.X, low));
        }
        else
        {
            a = new(fx + CardWidth + 7, fy + CardHeight / 2);
            d = new(tx - 9, ty + CardHeight / 2);
            double bend = Math.Max(24, (d.X - a.X) / 2);
            (b, c) = (new(a.X + bend, a.Y), new(d.X - bend, d.Y));
        }
        var middle = new Point((a.X + 3 * b.X + 3 * c.X + d.X) / 8, (a.Y + 3 * b.Y + 3 * c.Y + d.Y) / 8);
        var geometry = new PathGeometry([new PathFigure(a, [new BezierSegment(b, c, d, true)], false)]);
        geometry.Freeze();
        return (geometry, middle, back ? new(d.X, d.Y - 9) : new(d.X + 9, d.Y), back);
    }

    private void DrawHelp(FlowNode node, FlowNode helper)
    {
        Point a = new((node.X ?? 0) + CardWidth / 2, (node.Y ?? 0) + CardHeight / 2), b = new((helper.X ?? 0) + CardWidth / 2, (helper.Y ?? 0) + CardHeight / 2);
        Board.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = Help, StrokeThickness = 1.3, StrokeDashArray = [2, 4], IsHitTestVisible = false });
        var label = new Border { Background = Frozen(0xFF101016), Padding = new Thickness(5, 0, 5, 0), Child = Text("can ask", 10, Help), IsHitTestVisible = false };
        label.Measure(new System.Windows.Size(200, 40));
        // Nearer the step that asks, so the label also says which way round it is.
        Put(label, a.X + (b.X - a.X) * 0.5 - label.DesiredSize.Width / 2, a.Y + (b.Y - a.Y) * 0.5 - 7);
    }

    private void Put(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        Board.Children.Add(element);
    }

    // ------------------------------------------------------------ the mouse on the board

    private void Grab(FlowNode node, Border card, MouseButtonEventArgs e)
    {
        Focus();
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            OpenSession(node.Id);
            return;
        }
        if (_node != node.Id) SelectNode(node.Id);
        _moving = node;
        _moved = false;
        _grab = e.GetPosition(Board);
        _grab.Offset(-(node.X ?? 0), -(node.Y ?? 0));
        Board.CaptureMouse();
    }

    private void OnBoardDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (_node is not null || _link is not null) SelectNode(null);
    }

    private void OnBoardMove(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(Board);
        if (_moving is { } node)
        {
            double x = Math.Max(0, Math.Round((at.X - _grab.X) / 10) * 10), y = Math.Max(0, Math.Round((at.Y - _grab.Y) / 10) * 10);
            if (x == node.X && y == node.Y) return;
            (node.X, node.Y, _moved) = (x, y, true);
            Draw();
        }
        else if (_linkingFrom is { } from && _newLink is not null)
        {
            Point a = new((from.X ?? 0) + CardWidth, (from.Y ?? 0) + CardHeight / 2);
            _newLink.Data = new LineGeometry(a, at);
        }
    }

    private void OnBoardUp(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Board);
        var (from, moved) = (_linkingFrom, _moved);
        Board.ReleaseMouseCapture();   // ends the drag, in OnBoardLost
        if (moved) _ws.FlowUpdated(_host!.Id);
        if (from is null) return;
        var to = Def.Nodes.LastOrDefault(n => at.X >= n.X - 12 && at.X <= n.X + CardWidth && at.Y >= n.Y && at.Y <= n.Y + CardHeight);
        if (to is not null && to != from) Connect(from, to);
    }

    private void OnBoardLost(object sender, MouseEventArgs e)
    {
        if (_newLink is not null) Board.Children.Remove(_newLink);
        (_moving, _linkingFrom, _newLink, _moved) = (null, null, null, false);
        Refresh();
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        double scale = (Board.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        scale = Math.Clamp(scale + (e.Delta > 0 ? 0.1 : -0.1), 0.4, 1.6);
        Board.LayoutTransform = new ScaleTransform(scale, scale);
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || Flow is null) return;
        if (e.Key == Key.Delete && _node is not null) DeleteNode(_node);
        else if (e.Key == Key.Delete && _link is not null) DeleteLink(_link);
        else if (e.Key == Key.Delete && _gadget is not null) DeleteGadget(_gadget);
        else return;
        e.Handled = true;
    }

    // ------------------------------------------------------------ changing the workflow

    private void Connect(FlowNode from, FlowNode to)
    {
        bool loops = Def.Reaches(to.Id, from.Id);
        var link = new FlowLink { From = from.Id, To = to.Id, MaxPasses = loops ? FlowDefinition.DefaultPasses : null };
        if (from.Judges) link.When = loops ? FlowLink.Fail : FlowLink.Pass;
        if (from.Judges && Def.Links.Any(l => l.Id == link.Id)) link.When = link.When == FlowLink.Pass ? FlowLink.Fail : FlowLink.Pass;
        if (Def.Links.Any(l => l.Id == link.Id))
        {
            _ws.FlowNotice($"{from.Name} already links to {to.Name}.");
            return;
        }
        Def.Links.Add(link);
        Edited();
        SelectLink(link.Id);
    }

    private void Add(string kind)
    {
        if (Flow is null) return;
        if (Def.Nodes.Count >= FlowDefinition.MaxNodes)
        {
            _ws.FlowNotice($"A workflow has at most {FlowDefinition.MaxNodes} steps.");
            return;
        }
        var name = kind switch { FlowNode.Gate => "Review", FlowNode.User => "Your decision", _ => "New step" };
        if (Def.Nodes.Any(n => n.Name == name)) name += " " + (Def.Nodes.Count(n => n.Name.StartsWith(name, StringComparison.Ordinal)) + 1);
        var node = new FlowNode { Id = Def.FreeId(name), Name = name, Kind = kind, Agent = AgentProfiles.Id(_host!.Agent) };
        if (WorkspaceWindow.CannotRun(_host.Agent) is not null) node.Agent = "claude";
        if (kind == FlowNode.Gate) (node.Fresh, node.Tools.Edit) = (true, false);
        // After the selected step, and linked to it, when there is one.
        var after = Def.Node(_node);
        Def.Nodes.Add(node);
        if (after is not null)
        {
            (node.X, node.Y) = ((after.X ?? 0) + 280, after.Y ?? 60);
            while (Def.Nodes.Any(o => o != node && Math.Abs((o.X ?? 0) - node.X.Value) < CardWidth && Math.Abs((o.Y ?? 0) - node.Y.Value) < CardHeight + 20)) node.Y += 150;
            Def.Links.Add(new FlowLink { From = after.Id, To = node.Id, When = after.Judges && Def.Links.All(l => l.From != after.Id || l.When != FlowLink.Pass) ? FlowLink.Pass : after.Judges ? FlowLink.Fail : FlowLink.Always });
            if (Def.Links.Count(l => l.Id == Def.Links[^1].Id) > 1) Def.Links.RemoveAt(Def.Links.Count - 1);
        }
        else Def.Place();
        Edited();
        SelectNode(node.Id);
    }

    private void OnAddStep(object sender, RoutedEventArgs e) => Add(FlowNode.Work);
    private void OnAddGate(object sender, RoutedEventArgs e) => Add(FlowNode.Gate);
    private void OnAddDecision(object sender, RoutedEventArgs e) => Add(FlowNode.User);

    private void OnTidy(object sender, RoutedEventArgs e)
    {
        Def.Place(all: true);
        _ws.FlowUpdated(_host!.Id);
    }

    private void DeleteNode(string id)
    {
        if (Def.Node(id) is not { } node) return;
        bool active = Flow!.Run is { Open: true } run && run.Nodes.GetValueOrDefault(id)?.Active == true;
        if (!_ws.FlowConfirm(active ? $"{node.Name} has work under way. Remove it anyway? Its session stays open as an ordinary child session, and its result won't be used."
                : $"Remove {node.Name} and its links?" + (_ws.NodeTab(_host!.Id, id) is null ? "" : " Its session stays open as an ordinary child session."), "Remove a step")) return;
        Def.Nodes.Remove(node);
        Def.Links.RemoveAll(l => l.From == id || l.To == id);
        foreach (var n in Def.Nodes) n.Helpers.Remove(id);
        // A gadget tied to this step alone has nothing left to count; none tied would mean every step.
        Def.Gadgets.RemoveAll(g => g.Steps.Count == 1 && g.Steps[0] == id);
        foreach (var g in Def.Gadgets) g.Steps.Remove(id);
        _node = null;
        Edited();
        Inspect();
    }

    private void DeleteLink(string id)
    {
        Def.Links.RemoveAll(l => l.Id == id);
        _link = null;
        Edited();
        Inspect();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        if (_filling || Flow is null) return;
        Def.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Workflow" : NameBox.Text.Trim();
        _ws.FlowUpdated(_host!.Id);
    }

    /// <summary>An edit that can change how the run goes on.</summary>
    private void Edited()
    {
        _edited = Selected();
        Try(() => _ws.FlowEdited(_host!.Id));
    }

    /// <summary>An edit of words or settings that count from the next pass.</summary>
    private void Reworded()
    {
        _edited = Selected();
        _ws.FlowUpdated(_host!.Id);
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (FlowError e) { _ws.FlowNotice(e.Message); Problem(e.Message); }
        Refresh();
    }

    private async void Try(Func<Task> action)
    {
        try { await action(); }
        catch (FlowError e) { _ws.FlowNotice(e.Message); Problem(e.Message); }
        catch (Exception e) { Services.Log.Write($"workflow page: {e}"); Problem(e.Message); }
        Refresh();
    }

    private string? _problem;
    private DateTime _problemUntil;

    /// <summary>Say by the run's buttons why something wasn't done.</summary>
    private void Problem(string text) => (_problem, _problemUntil) = (text, DateTime.UtcNow.AddSeconds(12));

    private void OpenSession(string node)
    {
        if (_ws.NodeTab(_host!.Id, node) is { } tab) _ws.ShowFlow(tab, false);
        else _ws.FlowNotice("This step has no session yet. It gets one when the run reaches it.");
    }

    // ------------------------------------------------------------ templates

    private void FillWelcome()
    {
        WelcomeList.Children.Clear();
        foreach (var t in FlowTemplates.Saved().Concat(FlowTemplates.BuiltIn))
        {
            var chain = string.Join("  →  ", t.Definition.Ordered().Where(n => !t.Definition.IsHelperOnly(n)).Select(n => (n.Kind == FlowNode.Gate ? "◇ " : "") + n.Name));
            var body = new StackPanel
            {
                Children =
                {
                    Text(t.Name + (t.File is null ? "" : "   (yours)"), 13.5, Bright, bold: true),
                    Text(t.Description, 12, Dim, margin: new Thickness(0, 3, 0, 0), wrap: true),
                    Text(chain, 11, Help, margin: new Thickness(0, 5, 0, 0), wrap: true),
                },
            };
            var button = new Button { Content = body, Style = (Style)FindResource("Btn"), Background = CardFill, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 10, 14, 11), Margin = new Thickness(0, 0, 0, 8) };
            button.Click += (_, _) => Use(t);
            WelcomeList.Children.Add(button);
        }
    }

    private void Use(FlowTemplate template) => Try(() =>
    {
        var definition = FlowTemplates.Use(template, a => WorkspaceWindow.CannotRun(a) is null,
            WorkspaceWindow.CannotRun(_host!.Agent) is null ? _host.Agent : AgentKind.Claude);
        _node = _link = _gadget = null;
        _ws.SetFlow(_host, definition);
        Inspect();
        var changed = template.Definition.Nodes.Where(n => n.IsSession && definition.Node(n.Id)!.Agent != n.Agent).Select(n => n.Name).ToList();
        if (changed.Count > 0) Problem($"{string.Join(", ", changed)} got another agent, because the template's agent can't run here.");
    });

    private void OnTemplates(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        Item(menu, $"Save '{Def.Name}' as a template", () => Try(() =>
        {
            var file = FlowTemplates.FileFor(Def.Name);
            if (File.Exists(file) && !_ws.FlowConfirm($"Replace your template '{Def.Name}'?", "Save as a template")) return;
            FlowTemplates.Save(Def);
            _ws.FlowNotice($"Saved the template '{Def.Name}'.");
        }));
        menu.Items.Add(new Separator());
        foreach (var t in FlowTemplates.Saved().Concat(FlowTemplates.BuiltIn))
            Item(menu, (t.File is null ? "" : "★ ") + "Replace with " + t.Name, () =>
            {
                if (Flow!.Run is { Open: true }) _ws.FlowNotice("Stop the run before you replace the workflow.");
                else if (_ws.FlowConfirm($"Replace '{Def.Name}' with '{t.Name}'?\n\nSave this one as a template first if you want to keep it.", "Replace the workflow")) Use(t);
            }, t.Description);
        menu.Items.Add(new Separator());
        Item(menu, "Open the templates folder", () =>
        {
            Directory.CreateDirectory(FlowTemplates.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{FlowTemplates.Folder}\"") { UseShellExecute = true });
        });
        Item(menu, "Remove this workflow from the session", () =>
        {
            if (!_ws.FlowConfirm($"Remove '{Def.Name}' from this session?\n\nIts run ends and its results go. The steps' sessions stay open as ordinary child sessions.", "Remove the workflow")) return;
            Try(() => _ws.RemoveFlow(_host!));
            _ws.ShowFlow(_host!, true);
        });
        Open(menu, (UIElement)sender);
    }

    // ------------------------------------------------------------ the run

    private void FillRun()
    {
        var run = Flow!.Run;
        bool open = run is { Open: true };
        if (run is not null && _taskOfRun != run.Id)
        {
            _taskOfRun = run.Id;
            TaskBox.Text = run.Task;
        }
        TaskBox.IsReadOnly = open;
        TaskBox.Opacity = open ? 0.75 : 1;

        var problem = Def.Problems().FirstOrDefault();
        string line;
        Brush color = Dim;
        if (_problem is not null && DateTime.UtcNow < _problemUntil) (line, color) = (_problem, Needs);
        else if (!open && problem is not null) (line, color) = (problem, Needs);
        else if (run is null) line = "What should this run do? Every step sees this task.";
        else
        {
            var at = (run.EndedAt ?? DateTimeOffset.Now) - run.StartedAt;
            var last = run.Log.LastOrDefault()?.Text ?? "";
            line = (run.State switch { FlowRun.Running => "Running", FlowRun.Paused => "Paused", FlowRun.Done => "Finished", _ => "Stopped" })
                   + $"   ·   {(at.TotalMinutes < 1 ? "under a minute" : $"{(int)at.TotalMinutes} min")}   ·   {last}";
        }
        if (RunLine.Text != line) RunLine.Text = line;
        RunLine.Foreground = color;

        var want = run?.State + (problem is null) + open;
        if (RunButtons.Tag as string == want) return;
        RunButtons.Tag = want;
        RunButtons.Children.Clear();
        if (open)
        {
            if (run!.State == FlowRun.Paused) Action(RunButtons, "Continue", () => _ws.FlowDo(_host!.Id, e => e.Continue()), "Go");
            else Action(RunButtons, "Pause", () => _ws.FlowDo(_host!.Id, e => e.Pause()), tip: "Steps that are working finish their pass, and nothing new starts");
            Action(RunButtons, "Stop", () => _ws.FlowStop(_host!.Id), tip: "End the run and interrupt the steps that are working. Their sessions stay open.");
        }
        else Action(RunButtons, run is null ? "▶  Run" : "▶  Run again", () => _ws.FlowStart(_host!, TaskBox.Text), "Go",
            "Start the workflow on this task").IsEnabled = problem is null;
    }

    /// <summary>The questions the run waits on: decisions, loops at their limit, and steps that stopped.</summary>
    private void FillNeeds()
    {
        var run = Flow!.Run;
        var asking = run is { Open: true } ? Def.Nodes.Where(n => run.Nodes.GetValueOrDefault(n.Id)?.State is FlowNodeRun.Asking or FlowNodeRun.Attention).ToList() : [];
        var limits = run is { Open: true } ? Def.Links.Where(l => run.AtLimit.Contains(l.Id)).ToList() : [];
        var full = run is { Open: true } ? Def.Gadgets.Where(g => run.Gadgets.GetValueOrDefault(g.Id)?.Holds == true).ToList() : [];
        var want = string.Join("|", asking.Select(n => $"{n.Id}{n.Kind}{run!.Node(n.Id).State}{run.Node(n.Id).Passes}{run.Node(n.Id).Note}").Concat(limits.Select(l => l.Id + run!.Taken.GetValueOrDefault(l.Id)))
            .Concat(full.Select(g => $"{g.Id}{g.Name}{g.Limit}{g.Value(Def, run) >= g.Limit}")));
        if (want == _needsDrawn) return;
        _needsDrawn = want;
        NeedsList.Children.Clear();
        NeedsPanel.Visibility = want.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var gadget in full) NeedsAtLimit(gadget, run!);
        foreach (var node in asking)
        {
            var n = run!.Node(node.Id);
            var key = $"{node.Id}:{n.Passes}";
            NeedsList.Children.Add(Text(node.IsSession ? $"{node.Name} needs you" : node.Name, 13, Needs, bold: true));
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
            if (!node.IsSession)
            {
                if (node.Instructions.Trim().Length > 0) NeedsList.Children.Add(Text(node.Instructions.Trim(), 12, Bright, margin: new Thickness(0, 3, 0, 0), wrap: true));
                if (n.Inputs.Count > 0) NeedsList.Children.Add(Reading(string.Join("\n\n", n.Inputs.Select(r => FlowBrief.Render(Def, r, heading: true).Replace("### ", ""))), 130));
                Comment(key, "What to change, or a note for the next step");
                Action(buttons, "Approve", () => _ws.FlowDo(_host!.Id, e => e.Finish(node.Id, "pass", Said(key), null, FlowEngine.You)), "Go");
                Action(buttons, "Send back", () =>
                {
                    if (Said(key).Trim().Length == 0) throw new FlowError("Say what to change before you send it back.");
                    _ws.FlowDo(_host!.Id, e => e.Finish(node.Id, "fail", Said(key), null, FlowEngine.You));
                });
            }
            else
            {
                NeedsList.Children.Add(Text(n.Note ?? "", 12, Bright, margin: new Thickness(0, 3, 0, 0), wrap: true));
                Comment(key, "A note to go with the result, if you finish the step yourself");
                if (_ws.NodeTab(_host!.Id, node.Id) is not null) Action(buttons, "Open its session", () => OpenSession(node.Id), "Go");
                ActionAsync(buttons, "Do the pass again", () => _ws.RedoStep(_host!.Id, node.Id), "Give the step its work again, with its present agent and settings");
                if (node.Judges)
                {
                    Action(buttons, "Pass it yourself", () => _ws.FlowDo(_host!.Id, e => e.Finish(node.Id, "pass", Said(key), null, FlowEngine.You)));
                    Action(buttons, "Send it back yourself", () => _ws.FlowDo(_host!.Id, e => e.Finish(node.Id, "fail", Said(key), null, FlowEngine.You)));
                }
                else Action(buttons, "Count it as done", () => _ws.FlowDo(_host!.Id, e => e.Finish(node.Id, "done", Said(key), null, FlowEngine.You)),
                    tip: "Go on to the next step. It gets your note instead of this step's output.");
            }
            NeedsList.Children.Add(buttons);
        }
        foreach (var link in limits)
        {
            var (from, to) = (Def.Node(link.From)!, Def.Node(link.To)!);
            NeedsList.Children.Add(Text($"{from.Name} sent the work back to {to.Name} {Times(run!.Taken.GetValueOrDefault(link.Id))}, which is the limit", 13, Needs, bold: true));
            if (run.Node(from.Id).Last is { } last) NeedsList.Children.Add(Reading(FlowBrief.Render(Def, last, heading: false), 150));
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
            Action(buttons, "One more pass", () => _ws.FlowDo(_host!.Id, e => e.AnswerLimit(link.Id, "again")), "Go");
            Action(buttons, "Go on as it is", () => _ws.FlowDo(_host!.Id, e => e.AnswerLimit(link.Id, "continue")), tip: "Take the steps that follow a pass, or finish the run when there are none");
            Action(buttons, "Stop the run", () => _ws.FlowDo(_host!.Id, e => e.AnswerLimit(link.Id, "stop")));
            NeedsList.Children.Add(buttons);
        }

        static string Times(int n) => n == 1 ? "once" : $"{n} times";

        string Said(string key) => _comments.GetValueOrDefault(key, "");

        void Comment(string key, string hint)
        {
            NeedsList.Children.Add(Text(hint, 11, Dim, margin: new Thickness(0, 7, 0, 3)));
            var box = new TextBox { Style = (Style)FindResource("Input"), Text = Said(key), AcceptsReturn = true, MinHeight = 28, MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            box.TextChanged += (_, _) => _comments[key] = box.Text;
            NeedsList.Children.Add(box);
        }
    }

    // ------------------------------------------------------------ beside the board: how the selection stands

    private void FillLive()
    {
        var run = Flow!.Run;
        if (Def.Gadget(_gadget) is { } gadget)
        {
            LiveGadget(gadget, run);
            return;
        }
        if (Def.Node(_node) is not { } node)
        {
            var overall = _link is not null ? "link" : $"run{run?.Id}{run?.State}{run?.Log.Count}{string.Join('|', Def.Warnings())}";
            if (overall == _liveDrawn) return;
            _liveDrawn = overall;
            Live.Children.Clear();
            if (_link is null) FillOverview(run);
            return;
        }
        var n = run?.Nodes.GetValueOrDefault(node.Id);
        var tab = _ws.NodeTab(_host!.Id, node.Id);
        var (state, color) = StateOf(node);
        var want = $"{node.Id}{node.Kind}{node.Name}{state}{n?.Passes}{n?.Results.Count}{n?.State}{run?.State}{tab?.Id}{tab?.Title}{tab?.Agent}{node.Agent}{tab?.LaunchedWith == WorkspaceWindow.Signature(node)}{n?.Note}";
        if (want == _liveDrawn) return;
        _liveDrawn = want;
        Live.Children.Clear();
        Live.Children.Add(Text(state + (n is { Passes: > 0 } ? $"   ·   pass {n.Passes}" : ""), 12.5, color, bold: true));
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (tab is not null) Action(buttons, $"Open {tab.Title}", () => OpenSession(node.Id));
        if (run is not null) ActionAsync(buttons, n?.Active == true ? "Do the pass again" : "Run from here", () => _ws.RedoStep(_host!.Id, node.Id),
            n?.Active == true ? "Interrupt it and give it its work again, with its present settings" : "Give this step another pass from the latest results, and go on from there");
        if (tab is not null && node.IsSession && tab.Agent != node.AgentKind)
            ActionAsync(buttons, $"Switch to {AgentProfiles.DisplayName(node.AgentKind)} now", () => _ws.SwitchStepNow(_host!.Id, node.Id),
                "Otherwise it switches at its next pass. The new agent carries on from the conversation so far.");
        if (buttons.Children.Count > 0) Live.Children.Add(buttons);
        if (tab is not null && tab.Agent == node.AgentKind && !tab.IsEnded && tab.LaunchedWith != WorkspaceWindow.Signature(node))
            Live.Children.Add(Text("The new model, effort or tools count from its next pass.", 11, Busy, margin: new Thickness(0, 5, 0, 0), wrap: true));
        if (n is { Results.Count: > 0 })
        {
            Live.Children.Add(Heading(n.Results.Count == 1 ? "What it handed back" : $"What it handed back, newest of {n.Results.Count}"));
            Live.Children.Add(Reading(FlowBrief.Render(Def, n.Last!, heading: false), 220));
            if (n.Results.Count > 1)
                foreach (var r in n.Results.SkipLast(1).Reverse())
                {
                    var one = new Expander { Header = Text($"Pass {r.Pass}, {r.At.LocalDateTime:HH:mm}: {Shorten(r.Summary.Replace('\n', ' '), 46)}", 11, Dim), Margin = new Thickness(0, 3, 0, 0) };
                    one.Content = Reading(FlowBrief.Render(Def, r, heading: false), 180);
                    Live.Children.Add(one);
                }
        }
        Live.Children.Add(new Border { Height = 1, Background = CardLine, Margin = new Thickness(0, 14, 0, 2) });
    }

    private void FillOverview(FlowRun? run)
    {
        Live.Children.Add(Text("Select a step or a link to change it. Drag a step's right edge to another step to link them. Ctrl+wheel zooms.", 11.5, Dim, wrap: true));
        var notes = Def.Warnings().ToList();
        if (notes.Count > 0)
        {
            Live.Children.Add(Heading("Worth a look"));
            foreach (var w in notes) Live.Children.Add(Text("• " + w, 11.5, Needs, margin: new Thickness(0, 2, 0, 0), wrap: true));
        }
        if (run is null) return;
        if (!run.Open && FlowEngine.Final(Flow!) is { Count: > 0 } final)
        {
            Live.Children.Add(Heading("Result"));
            foreach (var r in final) Live.Children.Add(Reading(FlowBrief.Render(Def, r, heading: true).Replace("### ", ""), 320));
        }
        Live.Children.Add(Heading("What happened"));
        foreach (var l in run.Log.AsEnumerable().Reverse().Take(60))
            Live.Children.Add(Text($"{l.At.LocalDateTime:HH:mm}  {l.Text}", 11.5, Dim, margin: new Thickness(0, 2, 0, 0), wrap: true));
    }

    // ------------------------------------------------------------ the inspector

    private void Inspect()
    {
        Inspector.Children.Clear();
        _liveDrawn = "";
        if (Flow is null) return;
        _edited = Selected();
        if (Def.Node(_node) is { } node) InspectNode(node);
        else if (Def.Links.FirstOrDefault(l => l.Id == _link) is { } link) InspectLink(link);
        else if (Def.Gadget(_gadget) is { } gadget) InspectGadget(gadget);
        else
        {
            Box(Inspector, "What this workflow is for", Def.Description, v => Def.Description = v, lines: 2);
        }
    }

    private void InspectNode(FlowNode node)
    {
        Box(Inspector, "Name", node.Name, v => { if (v.Trim().Length > 0) node.Name = v.Trim(); });
        Inspector.Children.Add(Pair(
            Labeled("Kind", Choice(KindName(node.Kind), () => [(FlowNode.Work, "Work"), (FlowNode.Gate, "Gate: judges the work"), (FlowNode.User, "Your decision")], kind =>
            {
                if (node.Kind == kind) return;
                node.Kind = kind;
                // Only a session can feed a gadget.
                if (!node.IsSession)
                {
                    Def.Gadgets.RemoveAll(g => g.Steps.Count == 1 && g.Steps[0] == node.Id);
                    foreach (var g in Def.Gadgets) g.Steps.Remove(node.Id);
                }
                // A link from a work step can't ask for pass or fail, and one from a gate usually should.
                foreach (var l in Def.Links.Where(l => l.From == node.Id).ToList())
                    if (!node.Judges) l.When = FlowLink.Always;
                Def.Links = Def.Links.DistinctBy(l => l.Id).ToList();
                Edited();
                Inspect();
            })),
            node.IsSession ? Labeled("Agent", Choice(AgentProfiles.DisplayName(node.AgentKind), () => AgentMenu(node))) : new Border()));
        if (node.IsSession)
        {
            Inspector.Children.Add(Pair(
                Labeled("Model", ModelBox(node)),
                Labeled("Effort", Choice(node.Effort ?? "agent's setting", () => [("", "agent's setting"), .. AgentSettings.Efforts(node.AgentKind).Select(e => (e, e))], v =>
                {
                    node.Effort = v.Length == 0 ? null : v;
                    Reworded();
                    Inspect();
                }))));
            if (WorkspaceWindow.CannotRun(node.AgentKind) is { } why) Inspector.Children.Add(Text(why, 11.5, Needs, margin: new Thickness(0, 6, 0, 0), wrap: true));
        }

        Box(Inspector, node.IsSession ? "Instructions" : "What you are asked", node.Instructions, v => node.Instructions = v, lines: node.IsSession ? 6 : 2);
        if (!node.IsSession)
        {
            LinksFrom(node);
            Remove();
            return;
        }
        Box(Inspector, node.Kind == FlowNode.Gate ? "What good looks like: it passes only this" : "What good looks like", node.Good, v => node.Good = v, lines: 3);

        Fields(node, "Inputs it expects", "From the steps before it, by the names they hand over", node.Inputs);
        Box(Inspector, "Final output, in words", node.Output, v => node.Output = v, lines: 1);
        Fields(node, "Output it must hand back", "Agmen refuses a result without these", node.Outputs);

        LinksFrom(node);

        // ---- tools
        Inspector.Children.Add(Heading("Tools"));
        var note = Text(FlowLimits.Explain(node.AgentKind, node.Tools), 11, Dim, margin: new Thickness(0, 4, 0, 0), wrap: true);
        var ticks = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        Tick("Edit files", node.Tools.Edit, v => node.Tools.Edit = v);
        Tick("Run commands", node.Tools.Commands, v => node.Tools.Commands = v);
        Tick("Use the web", node.Tools.Web, v => node.Tools.Web = v);
        Tick("Start its own sessions", node.Tools.Children, v => node.Tools.Children = v);
        Inspector.Children.Add(ticks);
        var servers = node.Tools.Servers;
        var serverList = new WrapPanel { Margin = new Thickness(12, 0, 0, 0) };
        Inspector.Children.Add(Labeled("MCP servers", Choice(servers is null ? "All the agent has" : servers.Count == 0 ? "Only Agmen's" : "Only these",
            () => [("all", "All the agent has"), ("none", "Only Agmen's"), ("some", "Only these…")], v =>
            {
                node.Tools.Servers = v switch { "all" => null, "none" => [], _ => node.Tools.Servers is { Count: > 0 } kept ? kept : FlowLimits.Choices(node.AgentKind).Take(1).ToList() };
                Reworded();
                Inspect();
            })));
        if (servers is { Count: > 0 })
            foreach (var name in FlowLimits.Choices(node.AgentKind).Union(servers, StringComparer.OrdinalIgnoreCase))
            {
                var box = new CheckBox { Content = name, IsChecked = servers.Contains(name, StringComparer.OrdinalIgnoreCase) };
                box.Click += (_, _) =>
                {
                    servers.RemoveAll(s => s.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (box.IsChecked == true) servers.Add(name);
                    Reworded();
                };
                serverList.Children.Add(box);
            }
        Inspector.Children.Add(serverList);
        Inspector.Children.Add(note);

        // ---- helpers
        var others = Def.Nodes.Where(o => o != node && o.IsSession).ToList();
        if (others.Count > 0)
        {
            Inspector.Children.Add(Heading("Steps it can ask for help"));
            Inspector.Children.Add(Text("For a review or a piece of the work in the middle of its pass. The answer comes back to it.", 11, Dim, wrap: true));
            var list = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            foreach (var o in others)
            {
                var box = new CheckBox { Content = o.Name, IsChecked = node.Helpers.Contains(o.Id) };
                box.Click += (_, _) =>
                {
                    node.Helpers.Remove(o.Id);
                    if (box.IsChecked == true) node.Helpers.Add(o.Id);
                    Edited();
                };
                list.Children.Add(box);
            }
            Inspector.Children.Add(list);
        }

        TiedGadgets(node);

        // ---- passes
        Inspector.Children.Add(Heading("When it runs"));
        Inspector.Children.Add(Pair(
            Labeled("On another pass", Choice(node.Fresh ? "A new session" : "The same session", () => [("same", "The same session: it remembers"), ("fresh", "A new session: a fresh look")], v =>
            {
                node.Fresh = v == "fresh";
                Reworded();
                Inspect();
            })),
            Labeled("Starts when", Choice(node.StartOnAny ? "Any result arrives" : "All results arrive", () => [("all", "All results it waits for arrive"), ("any", "Any one result arrives")], v =>
            {
                node.StartOnAny = v == "any";
                Edited();
                Inspect();
            }))));
        Box(Inspector, "Folder", node.Folder ?? "", v => node.Folder = v.Trim().Length == 0 ? null : v.Trim(), hint: _host!.Cwd);
        Remove();

        void Remove()
        {
            var remove = new Button { Content = "Remove this step", Style = (Style)FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 18, 0, 0) };
            remove.Click += (_, _) => DeleteNode(node.Id);
            Inspector.Children.Add(remove);
        }

        void Tick(string label, bool on, Action<bool> set)
        {
            var box = new CheckBox { Content = label, IsChecked = on };
            box.Click += (_, _) =>
            {
                set(box.IsChecked == true);
                note.Text = FlowLimits.Explain(node.AgentKind, node.Tools);
                Reworded();
            };
            ticks.Children.Add(box);
        }
    }

    /// <summary>Where a step's result goes, and a menu to send it to another step, as dragging does on the board.</summary>
    private void LinksFrom(FlowNode node)
    {
        Inspector.Children.Add(Heading("Where its result goes"));
        var list = new WrapPanel();
        foreach (var l in Def.Links.Where(l => l.From == node.Id))
        {
            var text = $"→ {Def.Node(l.To)?.Name}" + (l.When == FlowLink.Always ? "" : $" on {l.When}") + (l.MaxPasses is { } max ? $", at most {max}×" : "");
            var go = new Button { Content = new TextBlock { Text = text }, Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 6, 5), ToolTip = "Change this link" };
            go.Click += (_, _) => SelectLink(l.Id);
            list.Children.Add(go);
        }
        var others = Def.Nodes.Where(o => o != node).ToList();
        if (others.Count > 0)
        {
            var add = new Button { Content = "+ Link to  ▾", Style = (Style)FindResource("Quiet"), Margin = new Thickness(0, 0, 0, 5) };
            add.Click += (_, _) =>
            {
                var menu = new ContextMenu();
                foreach (var o in others) Item(menu, o.Name, () => Connect(node, o));
                Open(menu, add);
            };
            list.Children.Add(add);
        }
        else if (list.Children.Count == 0) list.Children.Add(Text("Add another step to send it on.", 11, Dim));
        Inspector.Children.Add(list);
    }

    private void InspectLink(FlowLink link)
    {
        var (from, to) = (Def.Node(link.From)!, Def.Node(link.To)!);
        Inspector.Children.Add(Text($"{from.Name}  →  {to.Name}", 13.5, Bright, bold: true, trim: true));
        Inspector.Children.Add(Text($"{to.Name} gets what {from.Name} hands back.", 11.5, Dim, margin: new Thickness(0, 3, 0, 0), wrap: true));
        if (from.Judges)
            Inspector.Children.Add(Labeled("Taken when", Choice(link.When switch { FlowLink.Pass => "It passes the work", FlowLink.Fail => "It sends the work back", _ => "Always" },
                () => [(FlowLink.Pass, "It passes the work"), (FlowLink.Fail, "It sends the work back"), (FlowLink.Always, "Always")], v =>
                {
                    if (Def.Links.Any(l => l != link && l.Id == $"{link.From}>{link.To}:{v}"))
                    {
                        _ws.FlowNotice("There already is such a link between these two steps.");
                        return;
                    }
                    link.When = v;
                    _link = link.Id;
                    Edited();
                    Inspect();
                })));
        bool loops = Def.NeedsLimit(link);
        if (Def.IsLoop(link))
            Inspector.Children.Add(Text("This link closes a loop. The loop ends when a gate passes the work, or here:", 11.5, Dim, margin: new Thickness(0, 12, 0, 0), wrap: true));
        var counts = Enumerable.Range(1, 10).Append(15).Append(FlowDefinition.MostPasses).Select(n => ($"{n}", $"{n}")).ToList();
        Inspector.Children.Add(Pair(
            Labeled("At most, times in a run", Choice(link.MaxPasses?.ToString() ?? "no limit", () => loops ? counts : [("", "no limit"), .. counts], v =>
            {
                link.MaxPasses = int.TryParse(v, out var n) ? n : null;
                Edited();
                Inspect();
            })),
            link.MaxPasses is null ? new Border() : Labeled("And then", Choice(link.AtLimit switch { "continue" => "Go on", "stop" => "Stop the run", _ => "Ask me" },
                () => [("ask", "Ask me"), ("continue", "Go on, as if it had passed"), ("stop", "Stop the run")], v =>
                {
                    link.AtLimit = v;
                    Edited();
                    Inspect();
                }))));
        var remove = new Button { Content = "Remove this link", Style = (Style)FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 18, 0, 0) };
        remove.Click += (_, _) => DeleteLink(link.Id);
        Inspector.Children.Add(remove);
    }

    /// <summary>The named inputs or outputs of a step, each with its form.</summary>
    private void Fields(FlowNode node, string title, string hint, List<FlowField> fields)
    {
        Inspector.Children.Add(Heading(title));
        Inspector.Children.Add(Text(hint, 11, Dim, wrap: true));
        foreach (var f in fields.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var drop = new Button { Content = "✕", Style = (Style)FindResource("Quiet"), FontSize = 11, Margin = new Thickness(2, 0, 0, 0), ToolTip = "Remove it" };
            drop.Click += (_, _) => { fields.Remove(f); Reworded(); Inspect(); };
            DockPanel.SetDock(drop, Dock.Right);
            var optional = new CheckBox { Content = "needed", IsChecked = f.Required, FontSize = 11, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            optional.Click += (_, _) => { f.Required = optional.IsChecked == true; Reworded(); };
            DockPanel.SetDock(optional, Dock.Right);
            var type = Choice(TypeName(f.Type), () => FlowField.Types.Select(t => (t, TypeName(t))).ToList(), v => { f.Type = v; Reworded(); Inspect(); });
            type.Width = 82;
            type.Margin = new Thickness(5, 0, 0, 0);
            DockPanel.SetDock(type, Dock.Right);
            var name = Input(f.Name, v => f.Name = v.Trim());
            name.ToolTip = "Its name, which the next step uses";
            row.Children.Add(drop);
            row.Children.Add(optional);
            row.Children.Add(type);
            row.Children.Add(name);
            Inspector.Children.Add(row);
            var what = Input(f.Description, v => f.Description = v.Trim());
            what.ToolTip = "What it holds, and in what form";
            what.Margin = new Thickness(0, 3, 0, 0);
            Inspector.Children.Add(what);
        }
        var add = new Button { Content = "+ Add", Style = (Style)FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 4, 0, 0) };
        add.Click += (_, _) =>
        {
            var name = fields == node.Outputs ? "result" : "input";
            for (int i = 2; fields.Any(f => f.Name == name); i++) name = (fields == node.Outputs ? "result" : "input") + i;
            fields.Add(new FlowField { Name = name });
            Reworded();
            Inspect();
        };
        Inspector.Children.Add(add);

        static string TypeName(string t) => t switch { "yesno" => "yes / no", _ => t };
    }

    private FrameworkElement ModelBox(FlowNode node)
    {
        var panel = new DockPanel();
        var box = Input(node.Model ?? "", v => node.Model = v.Trim().Length == 0 ? null : v.Trim());
        box.ToolTip = "Empty uses the agent's setting";
        var more = new Button { Content = "▾", Style = (Style)FindResource("Pick"), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(3, 0, 0, 0) };
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            Item(menu, "agent's setting", () => box.Text = "");
            foreach (var m in AgentSettings.KnownModels(node.AgentKind)) Item(menu, m, () => box.Text = m);
            Open(menu, more);
        };
        DockPanel.SetDock(more, Dock.Right);
        panel.Children.Add(more);
        panel.Children.Add(box);
        return panel;
    }

    private ContextMenu AgentMenu(FlowNode node)
    {
        var menu = new ContextMenu();
        foreach (var a in AgentProfiles.All)
        {
            var why = WorkspaceWindow.CannotRun(a);
            var item = Item(menu, AgentProfiles.DisplayName(a) + (why is null ? "" : AgentProfiles.IsInstalled(a) ? " (not connected)" : " (not installed)"), () =>
            {
                if (node.AgentKind == a) return;
                (node.Agent, node.Model, node.Effort) = (AgentProfiles.Id(a), null, null);
                // Another agent has its own list of servers, so only names it has too stay chosen.
                if (node.Tools.Servers is { Count: > 0 } chosen) node.Tools.Servers = chosen.Intersect(FlowLimits.Choices(a), StringComparer.OrdinalIgnoreCase).ToList();
                Reworded();
                Inspect();
                Refresh();
            }, why);
            item.IsChecked = node.AgentKind == a;
            ToolTipService.SetShowOnDisabled(item, true);
            item.IsEnabled = AgentProfiles.IsInstalled(a);
        }
        return menu;
    }

    // ------------------------------------------------------------ pieces

    private static string KindName(string kind) => kind switch { FlowNode.Gate => "Gate", FlowNode.User => "Your decision", _ => "Work" };

    private void Box(StackPanel into, string label, string value, Action<string> set, int lines = 1, string? hint = null)
    {
        into.Children.Add(Heading(label));
        var box = Input(value, set);
        if (lines > 1)
        {
            box.AcceptsReturn = true;
            box.MinHeight = 12 + lines * 16;
            box.MaxHeight = 320;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        if (hint is not null) box.ToolTip = $"Empty uses {hint}";
        into.Children.Add(box);
    }

    private TextBox Input(string value, Action<string> set)
    {
        var box = new TextBox { Style = (Style)FindResource("Input"), Text = value };
        box.TextChanged += (_, _) =>
        {
            set(box.Text.ReplaceLineEndings("\n"));
            Reworded();
        };
        return box;
    }

    private Button Choice(string value, Func<ContextMenu> menu)
    {
        var button = new Button { Style = (Style)FindResource("Pick"), Content = Text(value + "  ▾", 12, Bright, trim: true) };
        button.Click += (_, _) => Open(menu(), button);
        return button;
    }

    private Button Choice(string value, Func<IReadOnlyList<(string Id, string Label)>> options, Action<string> pick) => Choice(value, () =>
    {
        var menu = new ContextMenu();
        foreach (var (id, label) in options()) Item(menu, label, () => pick(id));
        return menu;
    });

    private static MenuItem Item(ContextMenu menu, string header, Action click, string? tip = null)
    {
        // As a block of text, so an underscore in a name isn't taken for an access key.
        var item = new MenuItem { Header = new TextBlock { Text = header }, ToolTip = string.IsNullOrEmpty(tip) ? null : tip };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
        return item;
    }

    private static void Open(ContextMenu menu, UIElement at)
    {
        menu.PlacementTarget = at;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private Button Action(System.Windows.Controls.Panel into, string label, Action click, string style = "Btn", string? tip = null)
    {
        var button = new Button { Content = new TextBlock { Text = label }, Style = (Style)FindResource(style), ToolTip = tip, Margin = new Thickness(0, 0, 6, 4) };
        button.Click += (_, _) => Try(click);
        into.Children.Add(button);
        return button;
    }

    private void ActionAsync(System.Windows.Controls.Panel into, string label, Func<Task> click, string? tip = null)
    {
        var button = new Button { Content = new TextBlock { Text = label }, Style = (Style)FindResource("Btn"), ToolTip = tip, Margin = new Thickness(0, 0, 6, 4) };
        button.Click += (_, _) => { button.IsEnabled = false; Try(async () => { try { await click(); } finally { button.IsEnabled = true; } }); };
        into.Children.Add(button);
    }

    /// <summary>Text to read and copy, in a box that scrolls when it is long.</summary>
    private TextBox Reading(string text, double height) => new()
    {
        Style = (Style)FindResource("Input"), Text = text, IsReadOnly = true, MaxHeight = height, Margin = new Thickness(0, 5, 0, 0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderBrush = Brushes.Transparent,
    };

    private static TextBlock Heading(string text) => Text(text, 11.5, Dim, bold: true, margin: new Thickness(0, 13, 0, 4), wrap: true);

    private static StackPanel Labeled(string label, FrameworkElement control) => new() { Children = { Heading(label), control } };

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(10) }, new ColumnDefinition() } };
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static TextBlock Text(string text, double size, Brush brush, bool bold = false, Thickness? margin = null, bool wrap = false, bool trim = false) => new()
    {
        Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = margin ?? new Thickness(0),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = trim ? TextTrimming.CharacterEllipsis : TextTrimming.None, VerticalAlignment = VerticalAlignment.Center,
    };

    private static string Shorten(string text, int most) => text.Length <= most ? text : text[..(most - 1)] + "…";

    private static Brush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
