using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Plugins;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using UserControl = System.Windows.Controls.UserControl;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Agmen;

/// <summary>
/// The Workflow tab: the plugin's stages down the side, the sessions taking part across the
/// top, and in each cell what that session last reported for that stage. Approval stages wait
/// here for the user. Below the board, the plugin's roles and the skills each one brings.
/// </summary>
public partial class WorkflowView : UserControl
{
    private static readonly Brush Card = Frozen(0xFF1B1B24), CardCurrent = Frozen(0xFF262638), Line = Frozen(0xFF2A2A36);
    private static readonly Brush Primary = Frozen(0xFFF5F5FA), Secondary = Frozen(0xFF9A9AB0), Role = Frozen(0xFFC7B8F0);
    private static readonly Brush Working = Frozen(0xFFE8C07A), Done = Frozen(0xFF7BC99A), Failed = Frozen(0xFFF07C7C), Blocked = Frozen(0xFFFF9F5A);

    private WorkspaceWindow? _ws;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    // Each worktree's changes, worked out off the UI thread and shown on the next draw.
    private readonly Dictionary<string, string?> _changes = new(StringComparer.OrdinalIgnoreCase);
    private bool _measuring;

    public WorkflowView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { if (IsVisible) Reload(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
    }

    internal void Attach(WorkspaceWindow ws)
    {
        _ws = ws;
        ws.WorkflowChanged += () => { if (IsVisible) Reload(); };
    }

    /// <summary>The board's columns share the width, so a window that got wider or narrower draws it again.</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0 && IsVisible) Reload();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        _ws?.HideWorkflow();
    }

    internal void Reload()
    {
        Body.Children.Clear();
        if (_ws is null || WorkspaceWindow.ActivePlugin is not { } plugin) return;
        var run = _ws.Run;

        Body.Children.Add(Text(plugin.Label, 18, Primary, bold: true));
        if (plugin.Description.Length > 0) Body.Children.Add(new Border { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Child = Wrapped(plugin.Description, 12, Secondary, new Thickness(0, 4, 0, 0)) });

        if (run is null)
        {
            Body.Children.Add(Text("No run yet. Tell the primary what you want done; it starts the workflow and starts sessions for each stage.",
                12.5, Primary, margin: new Thickness(0, 16, 0, 0)));
            Body.Children.Add(Text("Stages:  " + string.Join("  →  ", plugin.Stages.Select(s => s.Name)), 12, Secondary, margin: new Thickness(0, 8, 0, 0)));
        }
        else
        {
            Body.Children.Add(Text(run.Title, 14, Primary, bold: true, margin: new Thickness(0, 16, 0, 2)));
            Body.Children.Add(Text($"Started {run.StartedAt.LocalDateTime:g}", 11, Secondary));
            Body.Children.Add(Board(plugin, run));
            MeasureChanges(run);
        }
        Body.Children.Add(Roles(plugin));
    }

    // ------------------------------------------------------------ the board

    private UIElement Board(WorkspacePlugin plugin, WorkflowRun run)
    {
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        // The sessions share the width there is, so a bake-off of three fits beside its primary without scrolling.
        const double stages = 160;
        var room = (Scroller.ViewportWidth - Body.Margin.Left - Body.Margin.Right - stages) / Math.Max(1, run.Lanes.Count);
        var width = Math.Clamp(Math.Floor(room), 170, 230);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(stages) });
        foreach (var _ in run.Lanes) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.RowDefinitions.Add(new RowDefinition());
        for (int c = 0; c < run.Lanes.Count; c++) Place(grid, LaneHeader(plugin, run, run.Lanes[c]), 0, c + 1);

        int current = plugin.StageIndex(run.Stage);
        for (int r = 0; r < plugin.Stages.Count; r++)
        {
            var stage = plugin.Stages[r];
            grid.RowDefinitions.Add(new RowDefinition());
            bool isCurrent = r == current;
            Place(grid, StageHeader(plugin, run, stage, isCurrent, r < current), r + 1, 0);
            for (int c = 0; c < run.Lanes.Count; c++)
            {
                var lane = run.Lanes[c];
                bool open = lane.Role == "primary" || _ws!.IsOpen(lane.TabId);
                bool ownStage = open && (stage.Role is { } role ? lane.Role == role : !stage.Approval && lane.Role == "primary");
                var chosen = stage.Choose && run.Approvals.TryGetValue(stage.Id, out var approval) && approval.Choice == lane.Name;
                Place(grid, stage.Approval ? Choice(chosen) : Cell(stage, lane, isCurrent, ownStage, open), r + 1, c + 1);
            }
        }
        return grid;
    }

    private UIElement LaneHeader(WorkspacePlugin plugin, WorkflowRun run, WorkflowLane lane)
    {
        var tab = _ws!.Tabs.FirstOrDefault(t => t.Id == lane.TabId);
        var panel = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        if (AgentProfiles.Parse(lane.Agent) is { } agent)
            top.Children.Add(new Border
            {
                Background = AgentProfiles.BadgeBrush(agent), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 1),
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Text(AgentProfiles.ShortName(agent), 9, Frozen(0xFF15151C), bold: true),
            });
        var name = Text(lane.Name, 12.5, Primary, bold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(name);
        panel.Children.Add(top);

        var role = lane.Role == "primary" ? $"{plugin.Icon} primary".Trim() : plugin.Role(lane.Role)?.Label ?? lane.Role;
        panel.Children.Add(Text(role, 11, Role, margin: new Thickness(0, 3, 0, 0), emoji: true));
        var (status, brush) = tab switch
        {
            null => ("closed", Secondary),
            { IsBusy: true } => ("working", Working),
            { IsWaiting: true } => ("waiting for you", Blocked),
            { IsEnded: true } => ("ended", Secondary),
            _ => ("idle", Secondary),
        };
        panel.Children.Add(Text("● " + status, 11, brush, margin: new Thickness(0, 2, 0, 0)));
        if (run.Worktrees.ContainsKey(lane.Folder) && _changes.TryGetValue(lane.Folder, out var changes) && changes is not null)
            panel.Children.Add(Text(changes, 11, Secondary, margin: new Thickness(0, 2, 0, 0)));

        var border = Box(panel, Card);
        border.Cursor = tab is null ? null : Cursors.Hand;
        border.ToolTip = tab is null ? "This session's tab is closed." : $"Open {lane.Name}\n{lane.Folder}";
        if (tab is not null) border.MouseLeftButtonUp += (_, _) => _ws.FocusTab(tab);
        return border;
    }

    private UIElement StageHeader(WorkspacePlugin plugin, WorkflowRun run, PluginStage stage, bool current, bool past)
    {
        var panel = new StackPanel();
        var mark = current ? "▶ " : past ? "✓ " : "";
        panel.Children.Add(Text(mark + stage.Name, 12.5, current ? Primary : Secondary, bold: current));
        var who = stage.Role is { } r ? plugin.Role(r)?.Label ?? r : stage.Approval ? "you" : "primary";
        panel.Children.Add(Text(who, 11, Role, margin: new Thickness(0, 2, 0, 0), emoji: true));

        if (stage.WaitsForUser)
        {
            if (stage.Gate.Length > 0) panel.Children.Add(Wrapped("Gate: " + stage.Gate, 11, Secondary, new Thickness(0, 4, 0, 0)));
            if (run.Approvals.TryGetValue(stage.Id, out var approval))
                panel.Children.Add(Text("✓ approved" + (approval.Choice is null ? "" : $": {approval.Choice}"), 11, Done, margin: new Thickness(0, 4, 0, 0)));
            else if (current)
            {
                if (!stage.Choose)
                    panel.Children.Add(Action("Approve", () => _ws!.ApproveStage(stage.Id, null)));
                else
                {
                    panel.Children.Add(Text("Whose result?", 11, Working, margin: new Thickness(0, 4, 0, 0)));
                    foreach (var lane in Workflow.Choices(run, _ws!.IsOpen))
                        panel.Children.Add(Action(lane.Name, () => _ws!.ApproveStage(stage.Id, lane.Name)));
                }
            }
            else panel.Children.Add(Text(stage.Approval ? "waits for you" : "then your approval", 11, Secondary, margin: new Thickness(0, 4, 0, 0)));
        }
        if (stage.Description.Length > 0) panel.ToolTip = stage.Description;
        return Box(panel, current ? CardCurrent : Card);
    }

    private static UIElement Cell(PluginStage stage, WorkflowLane lane, bool current, bool own, bool open)
    {
        var panel = new StackPanel();
        if (lane.Reports.TryGetValue(stage.Id, out var report))
        {
            var (glyph, brush) = report.State switch
            {
                "done" => ("✓ done", Done),
                "failed" => ("✕ failed", Failed),
                _ when !open => ("– closed", Secondary),
                "blocked" => ("■ blocked", Blocked),
                _ => ("● working", Working),
            };
            panel.Children.Add(Text(glyph, 11.5, brush, bold: true));
            if (report.Note is { } note)
            {
                var text = Text(note, 11, Primary, margin: new Thickness(0, 3, 0, 0));
                text.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(text);
            }
            panel.ToolTip = $"{report.State}, {report.At.LocalDateTime:t}" + (report.Note is null ? "" : $"\n{report.Note}");
        }
        else panel.Children.Add(Text(own ? "·" : "", 11.5, Secondary));
        return Box(panel, current ? CardCurrent : own ? Card : Brushes.Transparent);
    }

    /// <summary>An approval stage is the user's: only the result they chose is marked.</summary>
    private static UIElement Choice(bool chosen) => chosen
        ? Box(Text("★ chosen", 11.5, Done, bold: true), Card)
        : new Border();

    /// <summary>How far each worktree has moved, counted in the background; the next redraw shows it.</summary>
    private void MeasureChanges(WorkflowRun run)
    {
        if (_measuring || run.Worktrees.Count == 0) return;
        _measuring = true;
        var worktrees = run.Worktrees.ToList();
        Task.Run(() => worktrees.Select(w => (w.Key, Worktrees.Changes(w.Key, w.Value))).ToList())
            .ContinueWith(t =>
            {
                _measuring = false;
                if (t.IsCompletedSuccessfully)
                    foreach (var (folder, changes) in t.Result) _changes[folder] = changes;
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ------------------------------------------------------------ roles and skills

    private static UIElement Roles(WorkspacePlugin plugin)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 26, 0, 0) };
        panel.Children.Add(Text("Roles and skills", 14, Primary, bold: true));
        foreach (var role in plugin.Roles)
        {
            var line = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            line.Children.Add(Text(role.Label, 12.5, Role, bold: true, emoji: true, margin: new Thickness(0, 0, 10, 0)));
            if (role.Agents.Count > 0)
                foreach (var agent in role.Agents)
                    line.Children.Add(new Border
                    {
                        Background = AgentProfiles.BadgeBrush(agent), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 1),
                        Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = AgentProfiles.DisplayName(agent),
                        Child = Text(AgentProfiles.ShortName(agent), 9, Frozen(0xFF15151C), bold: true),
                    });
            panel.Children.Add(line);
            var skills = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var name in role.Skills)
            {
                var skill = plugin.Skills[name];
                skills.Children.Add(new Border
                {
                    Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 0, 6, 4), ToolTip = skill.Description,
                    Child = Text("⚙ " + skill.Name, 11, Primary),
                });
            }
            if (role.Skills.Count > 0) panel.Children.Add(skills);
        }
        if (plugin.PrimarySkills.Count > 0)
            panel.Children.Add(Text("The primary's skills: " + string.Join(", ", plugin.PrimarySkills), 11.5, Secondary, margin: new Thickness(0, 12, 0, 0)));
        panel.Children.Add(Text($"From {plugin.Folder}", 10.5, Secondary, margin: new Thickness(0, 12, 0, 0)));
        return panel;
    }

    // ------------------------------------------------------------ pieces

    private static Button Action(string label, Action click)
    {
        var button = new Button { Content = label };
        button.SetResourceReference(StyleProperty, "ActionButton");
        button.Click += (_, _) => click();
        return button;
    }

    private static Border Box(UIElement child, Brush background) => new()
    {
        Background = background, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 0, 6, 6), Child = child,
    };

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static TextBlock Text(string text, double size, Brush brush, bool bold = false, Thickness? margin = null, bool emoji = false) => new()
    {
        Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = margin ?? new Thickness(0), TextWrapping = TextWrapping.NoWrap,
        FontFamily = emoji ? new FontFamily("Segoe UI Emoji, Segoe UI") : System.Windows.SystemFonts.MessageFontFamily,
    };

    private static TextBlock Wrapped(string text, double size, Brush brush, Thickness margin)
    {
        var block = Text(text, size, brush, margin: margin);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static Brush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
