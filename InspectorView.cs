using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Inspect;
using Agmen.Memory;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Agmen;

/// <summary>
/// The selected session as its agent sees it, in its terminal's place or beside it: what fills its
/// context, the tools and instruction files it was given, its system prompt, and every record of
/// its conversation. Read from the agent's own files, again after each turn.
/// </summary>
public sealed class InspectorView : UserControl
{
    private const string Overview = "Overview", Context = "Context", Tools = "Tools", Memory = "Memory", Prompt = "System prompt", Conversation = "Conversation";
    private static readonly string[] Sections = [Overview, Context, Tools, Memory, Prompt, Conversation];

    // The categorical order for the parts of the context, stepped for a dark surface.
    private static readonly Color[] Palette =
    [
        Rgb(0x33, 0x8c, 0xed), Rgb(0xe7, 0x66, 0x24), Rgb(0x00, 0xa8, 0x88), Rgb(0xd2, 0x8e, 0x05),
        Rgb(0xe2, 0x4d, 0x8b), Rgb(0x0a, 0xac, 0x23), Rgb(0x98, 0x87, 0xef), Rgb(0xeb, 0x62, 0x63),
    ];

    private WorkspaceWindow? _ws;
    private HostedTab? _tab;
    private SessionInspection? _data;
    private string _section = Overview;
    private int _readTurns = -1;
    private DateTimeOffset _readAt;
    private CancellationTokenSource? _reading;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal };
    private readonly Border _body = new();
    private EntryKind? _filter;
    private InspectEntry? _show;

    public InspectorView()
    {
        Background = new SolidColorBrush(Rgb(0x11, 0x11, 0x17));
        var root = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 0) };
        var refresh = Button("Read again", () => _ = ReadAsync());
        refresh.ToolTip = "Read the session's files again. The inspector also reads them after each turn.";
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _title, _status } });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        var bar = new Border { Child = _bar, Margin = new Thickness(10, 8, 16, 0), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = new SolidColorBrush(Rgb(0x2a, 0x2a, 0x36)) };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_body);
        Content = root;
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
    }

    internal void Attach(WorkspaceWindow ws)
    {
        _ws = ws;
        _title.Foreground = Res("TextPrimary");
        _status.Foreground = Res("TextSecondary");
        foreach (var section in Sections)
        {
            var b = new Button { Content = section, Style = (Style)FindResource("ViewButton"), Margin = new Thickness(0, 0, 2, 0) };
            b.Click += (_, _) => { _section = section; Render(); };
            _bar.Children.Add(b);
        }
    }

    /// <summary>Show this session, reading its files when it's another one or has had a turn since.</summary>
    internal void Show(HostedTab tab)
    {
        if (tab != _tab)
        {
            (_tab, _data, _readTurns, _show, _filter) = (tab, null, -1, null, null);
            Render();
        }
        if (_readTurns != tab.TurnsEnded) _ = ReadAsync();
    }

    /// <summary>Open on a section.</summary>
    internal void ShowSection(string section)
    {
        if (Sections.Contains(section)) _section = section;
        Render();
    }

    private void Tick()
    {
        if (_tab is null || _reading is not null) return;
        // After each turn, once the agent has written it down.
        if (_tab.TurnsEnded != _readTurns && _tab.AtRestFor(TimeSpan.FromSeconds(2))) _ = ReadAsync();
        else UpdateStatus();
    }

    private async Task ReadAsync()
    {
        if (_tab is not { } tab || _ws is null) return;
        _reading?.Cancel();
        var cancel = _reading = new CancellationTokenSource();
        int turns = tab.TurnsEnded;
        _status.Text = "Reading the session's files…";
        try
        {
            var path = _ws.InspectTranscript(tab);
            var (agent, cwd) = (tab.Agent, tab.Cwd);
            var data = await Task.Run(() => SessionInspection.Read(agent, path, cwd, cancel.Token), cancel.Token);
            if (tab != _tab) return;
            (_data, _readTurns, _readAt) = (data, turns, DateTimeOffset.Now);
            Render();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_reading == cancel) _reading = null;
            UpdateStatus();
        }
    }

    private void UpdateStatus()
    {
        if (_reading is not null) return;
        _status.Text = _data is null ? "" : $"read {Ago(_readAt)}";
    }

    // ------------------------------------------------------------ the sections

    private void Render()
    {
        foreach (Button b in _bar.Children) b.Tag = (string)b.Content == _section ? "selected" : null;
        if (_tab is null) { _body.Child = null; return; }
        _title.Text = $"{_tab.Title}  ·  {AgentProfiles.DisplayName(_tab.Agent)}";
        if (_data is null) { _body.Child = Page(Text("Reading the session's files…", dim: true)); return; }
        // Without a transcript there is only what its files say; the other pages say why they are empty.
        if (_data is { Entries.Count: 0, Problem: { } problem } && (_section is Context or Conversation or Prompt || _section == Tools && _data.Tools.Count == 0))
        {
            _body.Child = Page(Text(problem, color: Res("AccentBusy")));
            return;
        }
        _body.Child = _section switch
        {
            Context => ContextPage(_data),
            Tools => ToolsPage(_data),
            Memory => MemoryPage(_data),
            Prompt => PromptPage(_data),
            Conversation => ConversationPage(_data),
            _ => OverviewPage(_data),
        };
    }

    private UIElement OverviewPage(SessionInspection d)
    {
        var page = new StackPanel();
        if (d.Problem is { } problem) page.Children.Add(Text(problem, color: Res("AccentBusy"), bottom: 10));
        var grid = Facts();
        Fact(grid, "Agent", string.Join("  ·  ", new[] { AgentProfiles.DisplayName(d.Agent), d.Version }.OfType<string>()));
        Fact(grid, "Model", string.Join("  ·  ", new[] { d.Model ?? _tab!.LaunchModel, d.Effort is null ? null : $"effort {d.Effort}" }.OfType<string>()));
        Fact(grid, "Permissions", d.Mode);
        Fact(grid, "Folder", _tab!.Cwd, () => OpenPath(_tab.Cwd));
        Fact(grid, "Conversation", d.SessionId ?? _tab.SessionId);
        Fact(grid, "Transcript", d.Transcript is null ? null : $"{d.Transcript}  ({Size(d.TranscriptBytes)})", d.Transcript is { } t ? () => OpenPath(t, select: true) : null);
        Fact(grid, "Started", d.Started is { } s ? $"{s.ToLocalTime():MMM d, h:mm tt}  ({Ago(s)})" : null);
        Fact(grid, "Turns", d.Turns > 0 ? $"{d.Turns:N0} {(d.Turns == 1 ? "message" : "messages")} from you or other sessions, {d.Usage.Count:N0} {(d.Usage.Count == 1 ? "request" : "requests")} to the model" : null);
        Fact(grid, "Context", ContextLine(d));
        Fact(grid, "Output", d.OutputTotal > 0 ? $"{d.OutputTotal:N0} tokens written by the model" : null);
        Fact(grid, "Cost", d.CostUsd is { } cost ? $"${cost:N2}, as Claude Code counts it" : null);
        Fact(grid, "Compactions", d.Compactions > 0 ? $"{d.Compactions}: the agent summarized the conversation to make room" : "none");
        Fact(grid, "Tools", d.Tools.Count > 0 ? $"{d.Tools.Count} from {d.Tools.Select(t => t.Group).Distinct().Count()} sources" + (d.Deferred.Count > 0 ? $", and {d.Deferred.Count} more by name only" : "") : d.ToolsNote);
        Fact(grid, "Instructions", d.Instructions.Count > 0 ? $"{d.Instructions.Count} file{(d.Instructions.Count == 1 ? "" : "s")}, about {d.Instructions.Sum(f => f.Chars) / 4:N0} tokens" : "no instruction files");
        var state = WorkingMemory.State(_tab.Id);
        Fact(grid, "Working memory", _ws!.KeepsMemory(_tab, state) ? $"on, updated {state.Updates} time{(state.Updates == 1 ? "" : "s")}" + (state.Refreshes > 0 ? $", started over {state.Refreshes} time{(state.Refreshes == 1 ? "" : "s")}" : "") : "off");
        page.Children.Add(grid);
        if (d.Usage.Count > 1) { page.Children.Add(Heading("Context at each request")); page.Children.Add(Chart(d)); }
        return Page(page);
    }

    private static string? ContextLine(SessionInspection d)
    {
        if (d.ContextNow == 0) return null;
        var line = $"{d.ContextNow:N0} tokens at the latest request";
        if (d.ContextWindow > 0) line += $", {d.ContextNow * 100.0 / d.ContextWindow:N0}% of the {d.ContextWindow / 1000:N0}k window";
        return line;
    }

    private UIElement ContextPage(SessionInspection d)
    {
        var page = new StackPanel();
        var parts = d.Breakdown();
        long total = parts.Sum(p => p.Tokens);
        page.Children.Add(Text(d.ContextNow > 0
            ? $"{d.ContextNow:N0} tokens in the context at the latest request, by {AgentProfiles.ShortName(d.Agent)}'s own count{(d.ContextWindow > 0 ? $", of a {d.ContextWindow:N0}-token window" : "")}."
            : "The agent recorded no token count, so these are estimates at about four characters a token.", bottom: 4));
        page.Children.Add(Text("The agent counts only the whole, so each part's share comes from the size of its text: the parts are approximate. "
            + (d.Compactions > 0 ? "Only what came after the last compaction is counted. " : "")
            + (d.ToolsInContext ? "" : "Antigravity reaches MCP tools through a tool of its own, so their definitions stay out of its context."), dim: true, bottom: 12));
        page.Children.Add(StackedBar(parts, total));
        var legend = Facts(columns: 5);
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            int row = legend.RowDefinitions.Count;
            legend.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(legend, new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Palette[i]), Margin = new Thickness(0, 4, 8, 0), VerticalAlignment = VerticalAlignment.Top }, row, 0);
            Cell(legend, Text(p.Name, dim: p.Tokens == 0, right: 18), row, 1);
            Cell(legend, Text(p.Tokens == 0 ? "–" : $"~{p.Tokens:N0}", dim: p.Tokens == 0, align: TextAlignment.Right, mono: true), row, 2);
            Cell(legend, Text(total == 0 || p.Tokens == 0 ? "" : Share(p.Tokens, total), dim: true, align: TextAlignment.Right, mono: true, left: 18), row, 3);
        }
        legend.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(legend);

        if (d.Usage.Count > 1) { page.Children.Add(Heading("Context at each request")); page.Children.Add(Chart(d)); }

        var largest = d.Entries.Skip(d.InContextFrom).Where(e => e.Counted > 0).OrderByDescending(e => e.Counted).Take(12).ToList();
        if (largest.Count > 0)
        {
            page.Children.Add(Heading("The largest records in the context"));
            double perChar = PerChar(d);
            var grid = Facts(columns: 3);
            foreach (var e in largest)
            {
                int row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Cell(grid, Text($"~{e.Counted * perChar:N0}", align: TextAlignment.Right, mono: true, right: 12), row, 0);
                Cell(grid, Text(KindName(e.Kind) + (e.Name is { } n ? $"  {n}" : ""), right: 12), row, 1);
                var preview = Link(Preview(e.Text, 110), () => { _show = e; _filter = null; ShowSection(Conversation); });
                Cell(grid, preview, row, 2);
            }
            page.Children.Add(grid);
        }
        return Page(page);
    }

    private UIElement ToolsPage(SessionInspection d)
    {
        var page = new StackPanel();
        double perChar = PerChar(d);
        long defs = d.Tools.Sum(t => t.Chars);
        if (d.Tools.Count > 0)
            page.Children.Add(Text($"{d.Tools.Count} tools{(d.ToolsInContext ? $" sent to the model with every request: about {defs * perChar:N0} tokens of definitions" : "")}.", bottom: 4));
        if (d.ToolsNote is { } note) page.Children.Add(Text(note, dim: true, bottom: 4));
        if (d.Tools.Count == 0 && d.ToolsNote is null) page.Children.Add(Text("This transcript doesn't record the tools the agent was given.", dim: true));
        foreach (var group in d.Tools.GroupBy(t => t.Group).OrderByDescending(g => g.Sum(t => t.Chars)))
        {
            var list = Facts(columns: 3);
            foreach (var t in group.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                int row = list.RowDefinitions.Count;
                list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Cell(list, Text(Short(t.Name, group.Key), mono: true, right: 14), row, 0);
                Cell(list, Text($"~{t.Chars * perChar:N0}", dim: true, mono: true, align: TextAlignment.Right, right: 14), row, 1);
                Cell(list, Text(t.Description, dim: true), row, 2);
            }
            var label = group.Key == "built-in" ? $"{AgentProfiles.ShortName(d.Agent)}'s own" : group.Key;
            page.Children.Add(Fold($"{label}  ·  {group.Count()} tool{(group.Count() == 1 ? "" : "s")}  ·  ~{group.Sum(t => t.Chars) * perChar:N0} tokens", list));
        }
        if (d.Deferred.Count > 0)
            page.Children.Add(Fold($"{d.Deferred.Count} more tools by name only: Claude Code loads one's definition when the model asks for it",
                Text(string.Join(",  ", d.Deferred), dim: true)));
        var calls = d.ToolCalls();
        if (calls.Count > 0)
        {
            page.Children.Add(Heading("Tool calls in this conversation"));
            var grid = Facts(columns: 3);
            AddRow(grid, Text("calls", dim: true, align: TextAlignment.Right, right: 14), Text("tool", dim: true, right: 14), Text("what they returned", dim: true));
            foreach (var (name, count, back) in calls)
                AddRow(grid, Text($"{count:N0}", mono: true, align: TextAlignment.Right, right: 14), Text(name, mono: true, right: 14), Text(back > 0 ? Size(back) + " of text" : "–", dim: true));
            page.Children.Add(grid);
        }
        return Page(page);
    }

    private UIElement MemoryPage(SessionInspection d)
    {
        var page = new StackPanel();
        page.Children.Add(Heading("Instruction files", top: 0));
        page.Children.Add(Text(d.Agent switch
        {
            AgentKind.Claude => "Claude Code reads CLAUDE.md files from the drive down to this folder, yours in ~/.claude, and its auto memory for this folder.",
            AgentKind.Codex => "Codex reads ~/.codex/AGENTS.md and an AGENTS.md in each folder from the repository root down to this one.",
            _ => "Antigravity reads ~/.gemini/GEMINI.md, and GEMINI.md and AGENTS.md from the repository root down to this folder.",
        } + " A file marked loaded is one the transcript names.", dim: true, bottom: 6));
        if (d.Instructions.Count == 0) page.Children.Add(Text("There are none for this session's folder.", dim: true));
        var preview = Mono(height: 260);
        var grid = Facts(columns: 4);
        foreach (var f in d.Instructions)
        {
            var path = f.Path;
            AddRow(grid,
                Text(f.Kind, dim: true, right: 14),
                Link(path, () => { preview.Text = ReadText(path); preview.Visibility = Visibility.Visible; }),
                Text($"~{f.Chars / 4:N0}", dim: true, mono: true, align: TextAlignment.Right, right: 0, left: 14),
                Text(f.Loaded == true ? "loaded" : "", color: Res("AccentIdle"), left: 12));
        }
        page.Children.Add(grid);
        preview.Visibility = Visibility.Collapsed;
        preview.Margin = new Thickness(0, 8, 0, 0);
        page.Children.Add(preview);

        page.Children.Add(Heading("Working memory"));
        var state = WorkingMemory.State(_tab!.Id);
        var notes = WorkingMemory.Notes(_tab.Id);
        bool on = _ws!.KeepsMemory(_tab, state);
        page.Children.Add(Text(on
            ? $"On. After each turn an outside observer updates these notes, and Agmen starts the session over from them when its conversation passes {state.Budget / 1000:N0}k tokens."
            : "Off. With it on, an outside observer keeps notes on what the session learns, and Agmen starts it over from them before its context grows too large.", dim: true, bottom: 6));
        if (!notes.IsEmpty)
        {
            var text = Mono(height: 220);
            text.Text = notes.Working.TrimEnd() + (notes.Lessons.Trim().Length > 0 ? "\n\n----- lessons -----\n\n" + notes.Lessons.TrimEnd() : "");
            page.Children.Add(text);
        }
        var open = Button("Working memory…", () => _ws.ShowMemory(_tab));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 8, 0, 0);
        page.Children.Add(open);

        if (d.Skills is { Length: > 0 } skills)
        {
            page.Children.Add(Heading("Skills"));
            page.Children.Add(Fold($"The skills listed to the model: about {skills.Length * PerChar(d):N0} tokens", Mono(skills, height: 300)));
        }
        return Page(page);
    }

    private UIElement PromptPage(SessionInspection d)
    {
        var dock = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var head = Text(d.SystemPrompt is { } p
            ? $"About {p.Length * PerChar(d):N0} tokens, sent with every request." + (d.Agent == AgentKind.Codex ? " Codex's own instructions, then the developer instructions it added at the start." : "")
            : d.SystemPromptNote ?? "", dim: true, bottom: 8);
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        if (d.SystemPrompt is { } prompt) dock.Children.Add(Mono(prompt));
        return dock;
    }

    // ---- the conversation

    private sealed record Row(string Time, string Kind, string Name, string Size, string Preview, Brush KindBrush, double Opacity, InspectEntry Entry);

    private static DataTemplate? _rowTemplate;
    private static Style? _rowStyle;

    private static Style RowStyle() => (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
          <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Border x:Name="Bd" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Background="Transparent" Padding="6,1">
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="#FF262634"/></Trigger>
                  <Trigger Property="IsSelected" Value="True"><Setter TargetName="Bd" Property="Background" Value="#FF34344A"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    private UIElement ConversationPage(SessionInspection d)
    {
        var grid = new Grid { Margin = new Thickness(16, 10, 16, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        void Filter(string label, EntryKind? kind)
        {
            int n = kind is null ? d.Entries.Count : d.Entries.Count(e => e.Kind == kind);
            var b = new Button { Content = $"{label}  {n:N0}", Style = (Style)FindResource("ViewButton"), Tag = _filter == kind ? "selected" : null };
            b.Click += (_, _) => { _filter = kind; _show = null; Render(); };
            filters.Children.Add(b);
        }
        Filter("Everything", null);
        foreach (var k in Enum.GetValues<EntryKind>().Where(k => d.Entries.Any(e => e.Kind == k))) Filter(KindName(k), k);
        Grid.SetRow(filters, 0);
        grid.Children.Add(filters);

        double perChar = PerChar(d);
        var rows = d.Entries.Select((e, i) => (e, i)).Where(x => _filter is null || x.e.Kind == _filter).Select(x => new Row(
            x.e.At?.ToLocalTime().ToString("MMM d HH:mm:ss") ?? "",
            KindName(x.e.Kind), x.e.Name ?? "",
            x.e.Counted == 0 ? "" : $"~{x.e.Counted * perChar:N0}",
            Preview(x.e.Text, 160),
            new SolidColorBrush(KindColor(x.e.Kind)),
            x.i < d.InContextFrom ? 0.45 : 1.0, x.e)).ToList();
        var list = new ListBox
        {
            ItemsSource = rows,
            ItemTemplate = _rowTemplate ??= RowTemplate(),
            ItemContainerStyle = _rowStyle ??= RowStyle(),
            Background = Res("CardBg"),
            BorderThickness = new Thickness(0),
            Foreground = Res("TextPrimary"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        Grid.SetRow(list, 1);
        grid.Children.Add(list);

        var note = Text(d.Compactions > 0 ? "Dimmed records came before the last compaction: the model no longer sees them, only a summary." : "", dim: true, top: 6, bottom: 4);
        Grid.SetRow(note, 2);
        grid.Children.Add(note);
        var detail = Mono();
        Grid.SetRow(detail, 3);
        grid.Children.Add(detail);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not Row row) return;
            _show = row.Entry;
            var e = row.Entry;
            detail.Text = $"{KindName(e.Kind)}{(e.Name is { } n ? $"  ·  {n}" : "")}  ·  {e.Chars:N0} characters"
                + (e.Counted != e.Chars ? $", of which the model sees about {e.Counted:N0}" : "")
                + (e.At is { } at ? $"  ·  {at.ToLocalTime():MMM d HH:mm:ss}" : "") + "\n\n" + e.Text;
        };
        SelectSoon();
        void SelectSoon() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            var pick = rows.FirstOrDefault(r => r.Entry == _show) ?? rows.LastOrDefault();
            if (pick is null) return;
            list.SelectedItem = pick;
            list.ScrollIntoView(pick);
        });
        return grid;
    }

    private DataTemplate RowTemplate() => (DataTemplate)XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid Opacity="{Binding Opacity}" Margin="0,1">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="112"/><ColumnDefinition Width="98"/><ColumnDefinition Width="170"/>
              <ColumnDefinition Width="64"/><ColumnDefinition Width="*"/>
            </Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Time}" Foreground="#FF8A8A9A" FontFamily="Cascadia Mono, Consolas" FontSize="11" Margin="0,DROP,0,0"/>
            <TextBlock Grid.Column="1" Text="{Binding Kind}" Foreground="{Binding KindBrush}" FontSize="11.5"/>
            <TextBlock Grid.Column="2" Text="{Binding Name}" FontFamily="Cascadia Mono, Consolas" FontSize="11" Margin="0,DROP,10,0" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="3" Text="{Binding Size}" Foreground="#FF8A8A9A" FontFamily="Cascadia Mono, Consolas" FontSize="11" TextAlignment="Right" Margin="0,DROP,12,0"/>
            <TextBlock Grid.Column="4" Text="{Binding Preview}" FontSize="11.5" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate>
        """.Replace("DROP", MonoDrop(11.5, 11).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------ charts

    private UIElement StackedBar(List<SessionInspection.Part> parts, long total)
    {
        var bar = new Grid { Height = 18 };
        if (total == 0) return bar;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Tokens == 0) continue;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(parts[i].Tokens, GridUnitType.Star) });
            var piece = new Border
            {
                Background = new SolidColorBrush(Palette[i]),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = $"{parts[i].Name}: ~{parts[i].Tokens:N0} tokens, {Share(parts[i].Tokens, total)}",
            };
            Grid.SetColumn(piece, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(piece);
        }
        return bar;
    }

    /// <summary>The context at each request, with a crosshair and the request's numbers under the pointer.</summary>
    private UIElement Chart(SessionInspection d)
    {
        var usage = d.Usage;
        long top = Math.Max(usage.Max(u => u.Context), d.ContextWindow > 0 && d.ContextWindow < usage.Max(u => u.Context) * 2 ? d.ContextWindow : 0);
        var canvas = new Canvas { Height = 150, Background = Brushes.Transparent, ClipToBounds = true, Margin = new Thickness(56, 0, 8, 0) };
        var axis = new Grid();
        axis.Children.Add(new TextBlock { Text = $"{top / 1000:N0}k", FontSize = 10.5, Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Top });
        axis.Children.Add(new TextBlock { Text = "0", FontSize = 10.5, Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 16) });
        var tip = new TextBlock { FontSize = 11.5, Foreground = Res("TextSecondary"), Margin = new Thickness(56, 4, 0, 0), Text = $"{usage.Count:N0} requests. Point at the line for one." };
        var host = new StackPanel();
        var frame = new Grid();
        frame.Children.Add(axis);
        frame.Children.Add(canvas);
        host.Children.Add(frame);
        host.Children.Add(tip);
        var line = new Polyline { Stroke = new SolidColorBrush(Palette[0]), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        var cross = new Line { Stroke = Res("TextSecondary"), StrokeThickness = 1, Visibility = Visibility.Collapsed };
        var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Palette[0]), Stroke = Background, StrokeThickness = 2, Visibility = Visibility.Collapsed };
        var grid1 = new Line { Stroke = new SolidColorBrush(Rgb(0x2a, 0x2a, 0x36)), StrokeThickness = 1 };
        canvas.Children.Add(grid1);
        canvas.Children.Add(line);
        canvas.Children.Add(cross);
        canvas.Children.Add(dot);
        Point At(int i, double w, double h) => new(usage.Count == 1 ? 0 : i * (w - 4) / (usage.Count - 1) + 2, h - 2 - (h - 4) * usage[i].Context / Math.Max(1, top));
        void Draw()
        {
            double w = canvas.ActualWidth, h = canvas.ActualHeight;
            if (w <= 0) return;
            var points = new PointCollection(usage.Count);
            for (int i = 0; i < usage.Count; i++) points.Add(At(i, w, h));
            line.Points = points;
            (grid1.X1, grid1.X2, grid1.Y1, grid1.Y2) = (0, w, 2, 2);
        }
        canvas.SizeChanged += (_, _) => Draw();
        canvas.MouseMove += (_, e) =>
        {
            double w = canvas.ActualWidth, h = canvas.ActualHeight;
            int i = (int)Math.Round(Math.Clamp(e.GetPosition(canvas).X - 2, 0, w) / Math.Max(1, w - 4) * (usage.Count - 1));
            i = Math.Clamp(i, 0, usage.Count - 1);
            var p = At(i, w, h);
            (cross.X1, cross.X2, cross.Y1, cross.Y2, cross.Visibility) = (p.X, p.X, 0, h, Visibility.Visible);
            Canvas.SetLeft(dot, p.X - 4);
            Canvas.SetTop(dot, p.Y - 4);
            dot.Visibility = Visibility.Visible;
            var u = usage[i];
            tip.Text = $"Request {i + 1:N0}{(u.At is { } at ? $" at {at.ToLocalTime():MMM d HH:mm:ss}" : "")}:  {u.Context:N0} tokens in the context, {u.Output:N0} written";
            tip.Foreground = Res("TextPrimary");
        };
        canvas.MouseLeave += (_, _) => { cross.Visibility = dot.Visibility = Visibility.Collapsed; };
        return host;
    }

    // ------------------------------------------------------------ helpers

    /// <summary>A part's share in percent. A part that is there never shows as none of it.</summary>
    private static string Share(long tokens, long total) => tokens * 200 < total ? "<1%" : $"{tokens * 100.0 / total:N0}%";

    /// <summary>Tokens per character of text: the agent's count over the text in the context, or a quarter.</summary>
    private static double PerChar(SessionInspection d)
    {
        var parts = d.Breakdown();
        long chars = parts.Sum(p => p.Chars);
        return d.ContextNow > 0 && chars > 0 ? (double)d.ContextNow / chars : 0.25;
    }

    private static string KindName(EntryKind kind) => kind switch
    {
        EntryKind.User => "You",
        EntryKind.Assistant => "Reply",
        EntryKind.Thinking => "Thinking",
        EntryKind.ToolCall => "Tool call",
        EntryKind.ToolResult => "Tool result",
        EntryKind.Added => "Added",
        _ => "Summary",
    };

    private static Color KindColor(EntryKind kind) => kind switch
    {
        EntryKind.User => Palette[3],
        EntryKind.Assistant => Palette[4],
        EntryKind.Thinking => Palette[5],
        EntryKind.ToolCall => Palette[6],
        EntryKind.ToolResult => Palette[7],
        EntryKind.Added => Palette[2],
        _ => Palette[0],
    };

    private static string Short(string tool, string group) =>
        group != "built-in" && tool.StartsWith($"mcp__{group}__", StringComparison.Ordinal) ? tool[(group.Length + 7)..] : tool;

    private static string Preview(string text, int max)
    {
        var line = string.Join(' ', text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }

    private static string ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Couldn't read it: {ex.Message}"; }
    }

    private static void OpenPath(string path, bool select = false)
    {
        try
        {
            if (select) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Services.Log.Write($"inspector: couldn't open {path}: {ex.Message}"); }
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1 << 20 => $"{bytes / 1048576.0:N1} MB",
        >= 1 << 10 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} bytes",
    };

    private static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;
        return span.TotalSeconds < 60 ? "just now" : span.TotalMinutes < 60 ? $"{span.TotalMinutes:N0} min ago"
            : span.TotalHours < 48 ? $"{span.TotalHours:N0} h ago" : $"{span.TotalDays:N0} days ago";
    }

    private static UIElement Page(UIElement content) => new ScrollViewer
    {
        Content = new Border { Child = content, Padding = new Thickness(16, 12, 16, 20) },
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private TextBlock Heading(string text, double top = 22) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary"), Margin = new Thickness(0, top, 0, 6) };

    private TextBlock Text(string text, bool dim = false, Brush? color = null, double top = 0, double bottom = 0, double right = 0, double left = 0,
        TextAlignment align = TextAlignment.Left, bool mono = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = align,
        FontSize = mono ? 12 : 12.5,
        FontFamily = mono ? MonoFont : FontFamily,
        Foreground = color ?? Res(dim ? "TextSecondary" : "TextPrimary"),
        Margin = new Thickness(left, top + (mono ? MonoDrop(12.5, 12) : 0), right, bottom),
    };

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    /// <summary>How far down monospaced text starts, so that it stands on the same line as the text beside it.</summary>
    private double MonoDrop(double size, double monoSize) => Math.Max(0, FontFamily.Baseline * size - MonoFont.Baseline * monoSize);

    private TextBlock Link(string text, Action click)
    {
        var t = Text(text);
        t.Cursor = Cursors.Hand;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.TextWrapping = TextWrapping.NoWrap;
        t.MouseEnter += (_, _) => t.TextDecorations = TextDecorations.Underline;
        t.MouseLeave += (_, _) => t.TextDecorations = null;
        t.MouseLeftButtonUp += (_, _) => click();
        return t;
    }

    private TextBox Mono(string text = "", double height = double.NaN) => new()
    {
        Text = text,
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = MonoFont,
        FontSize = 12,
        Padding = new Thickness(8),
        Height = height,
        Background = Res("CardBg"),
        Foreground = Res("TextPrimary"),
        CaretBrush = Res("TextPrimary"),
        BorderThickness = new Thickness(0),
    };

    private Expander Fold(string header, UIElement content) => new()
    {
        Header = new TextBlock { Text = header, Foreground = Res("TextPrimary"), FontSize = 12.5 },
        Content = new Border { Child = content, Padding = new Thickness(22, 4, 0, 8) },
        Foreground = Res("TextPrimary"),
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static Grid Facts(int columns = 2)
    {
        var grid = new Grid();
        for (int i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == columns - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        return grid;
    }

    private void Fact(Grid grid, string label, string? value, Action? open = null)
    {
        if (string.IsNullOrEmpty(value)) return;
        AddRow(grid, Text(label, dim: true, right: 18, bottom: 5), open is null ? Text(value, bottom: 5) : Link(value, open));
    }

    private static void AddRow(Grid grid, params UIElement[] cells)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < cells.Length; i++) Cell(grid, cells[i], row, i);
    }

    private static void Cell(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private Button Button(string label, Action click)
    {
        var b = new Button { Content = label, Style = (Style)System.Windows.Application.Current.FindResource("ToolButton"), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return b;
    }

    private static Brush Res(string key) => (Brush)System.Windows.Application.Current.FindResource(key);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
