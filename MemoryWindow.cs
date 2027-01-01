using System.IO;
using System.Windows;
using System.Windows.Controls;
using Agmen.Memory;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using FontFamily = System.Windows.Media.FontFamily;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Agmen;

/// <summary>A session's working memory: its two notes to read and edit, whether it keeps them, and its budget.</summary>
internal sealed class MemoryWindow : Window
{
    private readonly WorkspaceWindow _ws;
    private readonly Guid _tab;
    private readonly CheckBox _keep = new(), _all = new();
    private readonly TextBox _budget = new() { Width = 90, Padding = new Thickness(4, 2, 4, 2) };
    private readonly TextBox _working = Note(), _lessons = Note();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), FontSize = 12 };
    private readonly Button _addLessons;
    private bool _edited;

    internal MemoryWindow(WorkspaceWindow ws, Guid tab)
    {
        (_ws, _tab) = (ws, tab);
        var title = ws.TabById(tab)?.Title ?? "session";
        Title = $"Working memory: {title}";
        Width = 860;
        Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Res("PanelBg");
        Foreground = Res("TextPrimary");
        DarkFrame.Apply(this);

        var page = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(Line("After each turn, a separate Opus 5.5 call at medium effort reads what the turn added and updates these notes. "
            + "The session's own context pays nothing for it, but each turn costs one call. When the conversation passes the budget, "
            + "Agmen starts the session over from the notes, and the session can still search the whole earlier conversation.", dim: true));
        _keep.Content = Line("Keep a working memory for this session");
        _keep.Margin = new Thickness(0, 10, 0, 0);
        top.Children.Add(_keep);
        var budget = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 6, 0, 0) };
        budget.Children.Add(Line("Start it over from these notes when its conversation passes "));
        budget.Children.Add(_budget);
        budget.Children.Add(Line(" tokens, not counting the agent's own instructions and tools"));
        top.Children.Add(budget);
        _all.Content = Line("Keep one for every session in this workspace that doesn't choose otherwise"
            + (Flows.FlowFeature.Enabled ? " (not workflow steps)" : ""));
        _all.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(_all);
        top.Children.Add(_status);
        page.Children.Add(top);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var agent = ws.TabById(tab)?.Agent ?? Agents.AgentKind.Claude;
        _addLessons = Action(buttons, $"Add the lessons to {WorkingMemory.InstructionsFile(agent)}", AddLessons);
        Action(buttons, "Update the notes now", async () => { if (Save() && _ws.TabById(_tab) is { } t) await _ws.ObserveAsync(t); });
        Action(buttons, "Start over from the notes now", async () =>
        {
            if (!Save() || _ws.TabById(_tab) is not { } t) return;
            if (WorkingMemory.Notes(_tab).Working.Trim().Length == 0) { _status.Text = "There's no working context to start from yet."; return; }
            await _ws.StartOverAsync(t, "you asked");
        });
        Action(buttons, "Save", () => Save());
        Action(buttons, "Close", Close);
        page.Children.Add(buttons);

        var notes = new Grid();
        notes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        notes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        Place(notes, Line("Working context: what the session needs to carry on", bold: true), 0);
        Place(notes, _working, 1);
        Place(notes, Line("Lessons: what is worth keeping beyond this session", bold: true, top: 10), 2);
        Place(notes, _lessons, 3);
        page.Children.Add(notes);
        Content = page;

        _working.TextChanged += (_, _) => _edited = true;
        _lessons.TextChanged += (_, _) => _edited = true;
        Load(notesToo: true);
        ws.MemoryChanged += OnChanged;
        Closed += (_, _) => ws.MemoryChanged -= OnChanged;
    }

    private void OnChanged(Guid tab)
    {
        if (tab != _tab) return;
        Load(notesToo: !_edited);
    }

    private void Load(bool notesToo)
    {
        var state = WorkingMemory.State(_tab);
        var tab = _ws.TabById(_tab);
        _keep.IsChecked = tab is not null ? _ws.KeepsMemory(tab, state) : state.On == true;
        _all.IsChecked = _ws.MemoryForAll;
        _budget.Text = state.Budget.ToString();
        if (notesToo)
        {
            var notes = WorkingMemory.Notes(_tab);
            (_working.Text, _lessons.Text) = (notes.Working.TrimEnd(), notes.Lessons.TrimEnd());
            _edited = false;
        }
        long context = tab?.Session?.Info.ContextTokens ?? 0;
        var parts = new List<string>
        {
            state.Updated is { } at ? $"Updated {Ago(at)}, {state.Updates} time{(state.Updates == 1 ? "" : "s")} so far"
                : _keep.IsChecked == true ? "Not updated yet: it updates after the session's next turn" : "Off for this session",
            // Until the first update has measured it, how much of the context is conversation isn't known.
            context > 0 && state.Fixed is { } fixedPart ? $"conversation {WorkingMemory.Used(context, state) / 1000:N0}k of a {state.Budget / 1000:N0}k budget"
                + (fixedPart > 0 ? $", and {fixedPart / 1000:N0}k of instructions and tools" : "") : "",
            state.Refreshes > 0 ? $"started over {state.Refreshes} time{(state.Refreshes == 1 ? "" : "s")}" : "",
        };
        _status.Text = string.Join(" · ", parts.Where(p => p.Length > 0)) + (state.Problem is { } problem ? $"\nLast try failed: {problem}" : "");
        _status.Foreground = state.Problem is null ? Res("TextSecondary") : Res("AccentBusy");
        _addLessons.IsEnabled = tab is not null && _lessons.Text.Trim().Length > 0;
    }

    private bool Save()
    {
        if (!long.TryParse(_budget.Text.Replace(",", "").Trim(), out long budget) || budget < 10_000)
        {
            _status.Text = "The budget is a number of tokens, 10000 or more.";
            _status.Foreground = Res("AccentBusy");
            return false;
        }
        var state = WorkingMemory.State(_tab);
        bool keep = _keep.IsChecked == true;
        _ws.MemoryForAll = _all.IsChecked == true;
        // Only a choice that differs from the workspace's is the session's own.
        state.On = _ws.TabById(_tab) is { FlowNode: null } && keep == _ws.MemoryForAll ? null : keep;
        state.Budget = budget;
        WorkingMemory.Save(_tab, state);
        if (_edited) WorkingMemory.Save(_tab, new MemoryNotes(_working.Text, _lessons.Text));
        _edited = false;
        Load(notesToo: false);
        return true;
    }

    private void AddLessons()
    {
        if (_ws.TabById(_tab) is not { } tab || _lessons.Text.Trim().Length == 0) return;
        var file = Path.Combine(tab.Cwd, WorkingMemory.InstructionsFile(tab.Agent));
        if (MessageBox.Show(this, $"Add these lessons to {file}, under a heading of their own?\n\nAgents read that file at the start of every session in this folder.",
                "Add the lessons", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            Save();
            WorkingMemory.AddLessonsTo(tab.Cwd, tab.Agent, _lessons.Text);
            _status.Text = $"Added the lessons to {file}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = $"Couldn't add them: {ex.Message}"; }
    }

    private static TextBox Note() => new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12,
        Padding = new Thickness(6),
        Margin = new Thickness(0, 4, 0, 0),
        Background = Res("CardBg"),
        Foreground = Res("TextPrimary"),
        CaretBrush = Res("TextPrimary"),
        BorderThickness = new Thickness(0),
    };

    private static TextBlock Line(string text, bool dim = false, bool bold = false, double top = 0) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Res(dim ? "TextSecondary" : "TextPrimary"),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = new Thickness(0, top, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static void Place(Grid grid, UIElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    private static Button Action(System.Windows.Controls.Panel into, string label, Action click)
    {
        var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0), Style = (Style)System.Windows.Application.Current.FindResource("ToolButton") };
        button.Click += (_, _) => click();
        into.Children.Add(button);
        return button;
    }

    private static Brush Res(string key) => (Brush)System.Windows.Application.Current.FindResource(key);

    private static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;
        return span.TotalMinutes < 1 ? "just now" : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago" : at.LocalDateTime.ToString("d MMM HH:mm");
    }
}
