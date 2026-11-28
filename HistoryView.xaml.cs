using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Agmen;

/// <summary>
/// The History tab's page: the sessions closed in Agmen, each in the tree it came from, and each
/// agent's other sessions from the past week, including ones started outside Agmen. A session open
/// in a tab isn't listed. Reopen continues one conversation; reopening a session with the ones
/// under it brings back its whole tree, each session under its old parent.
/// </summary>
public partial class HistoryView : UserControl
{
    private static readonly TimeSpan Lookback = TimeSpan.FromDays(7);

    private WorkspaceWindow _workspace = null!;
    private IReadOnlyList<FoundSession> _found = Array.Empty<FoundSession>();
    private bool _searching;
    private bool _refreshQueued;
    private List<Group> _groups = new();

    /// <summary>One tree, or one session found in an agent's records. The filter shows or hides it whole.</summary>
    private sealed record Group(List<Row> Rows, bool Closed);

    public HistoryView()
    {
        InitializeComponent();
    }

    internal void Attach(WorkspaceWindow workspace)
    {
        _workspace = workspace;
        Description.Text = AppPaths.IsDefaultWorkspace
            ? "The sessions you closed in Agmen, each under the session it was under, and each agent's other sessions "
              + "from the past week. Reopen one to continue its conversation in a tab."
            : $"The sessions you closed in the {AppPaths.WorkspaceName} workspace, each under the session it was under. "
              + "Reopen one to continue its conversation in a tab.";
    }

    /// <summary>Read the history again now, and each agent's records in the background.</summary>
    internal async void Reload()
    {
        Build();
        if (!AppPaths.IsDefaultWorkspace || _searching) return;
        _searching = true;
        ApplyFilter();
        try
        {
            var scope = WorkspaceSessions.Current;
            _found = await Task.Run(() => SessionDiscovery.Recent(Lookback).Where(s => scope.Visible(s.Agent, s.SessionId)).ToList());
        }
        catch (Exception ex) { Log.Write($"history: couldn't read the agents' sessions: {ex.Message}"); }
        finally { _searching = false; }
        Build();
    }

    /// <summary>Rebuild the list once the current burst of changes is over, keeping what the agents' records gave.</summary>
    internal void RequestRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshQueued = false;
            if (IsVisible) Build();
        });
    }

    /// <summary>Typing goes to the filter. Only in the active window: focus never pulls a window forward.</summary>
    internal void FocusSearch() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (Window.GetWindow(this) is not { IsActive: true }) return;
            Search.Focus();
            Keyboard.Focus(Search);
        });

    // ----------------------------------------------------------- the list

    private void Build()
    {
        var ws = _workspace;
        var history = ws.HistoryEntries;
        var closed = history.Where(e => AgentProfiles.Parse(e.Agent) is { } a && ws.TabFor(a, e) is null).ToList();
        var open = ws.Tabs.Select(t => t.Id).ToHashSet();
        var groups = HistoryTree.Build(closed, open).Select(f => new Group(FamilyRows(f), Closed: true)).ToList();
        foreach (var f in _found)
        {
            if (ws.TabFor(f.Agent, f.SessionId) is not null
                || history.Any(e => e.Agent == AgentProfiles.Id(f.Agent) && Same(e.SessionId, f.SessionId))) continue;
            groups.Add(new Group(new List<Row> { FoundRow(f) }, Closed: false));
        }
        _groups = groups;
        ApplyFilter();
    }

    private List<Row> FamilyRows(HistoryTree.Family family)
    {
        var rows = new List<Row>();
        int depth = 0;
        if (family.OpenParent is { } id && _workspace.Tabs.FirstOrDefault(t => t.Id == id) is { } parent)
        {
            // Sessions closed from under a session that is still open: they can go back under it.
            var all = family.All.Select(n => n.Entry).ToList();
            var name = parent.IsPrimary ? "★ Primary session" : parent.Title;
            rows.Add(new Row
            {
                IsOpenParent = true,
                Agent = parent.Agent,
                Primary = parent.IsPrimary,
                Folder = parent.Cwd,
                Title = name,
                Detail = $"open   ·   {Sessions(all.Count, "closed session")} {(all.Count == 1 ? "was" : "were")} under it",
                Tooltip = $"{AgentProfiles.DisplayName(parent.Agent)} in {parent.Cwd}",
                SearchText = name,
                TreeText = all.Count == 1 ? "Reopen it under this one" : $"Reopen all {all.Count} under it",
                TreeTooltip = "Reopen the closed sessions listed under it, each in its old place",
                OnTree = () => _workspace.Reopen(all),
                OnGoTo = () => _workspace.FocusTab(parent),
            });
            depth = 1;
        }
        foreach (var top in family.Tops) AddNode(rows, top, depth, underOpen: depth > 0);
        return rows;
    }

    private void AddNode(List<Row> rows, HistoryTree.Node node, int depth, bool underOpen)
    {
        var e = node.Entry;
        var agent = AgentProfiles.Parse(e.Agent) ?? AgentKind.Claude;
        var subtree = node.Subtree();
        int below = subtree.Count - 1;
        var title = e.Primary ? "★ Primary session" : e.Title;
        rows.Add(new Row
        {
            Agent = agent,
            Primary = e.Primary,
            IsClosedSession = true,
            Folder = e.Cwd,
            Depth = depth,
            Title = title,
            Note = e.Note,
            Detail = DetailOf(node, agent, underOpen),
            Tooltip = $"{AgentProfiles.DisplayName(agent)} session {(string.IsNullOrEmpty(e.SessionId) ? "that hadn't started its own conversation yet" : e.SessionId)}\n{e.Cwd}",
            SearchText = $"{title} {e.Cwd} {AgentProfiles.DisplayName(agent)} {AgentProfiles.ShortName(agent)} {e.Note} {e.ParentTitle}",
            ReopenTooltip = below == 0 ? "Continue its conversation in a tab" : "Continue its conversation in a tab, without the sessions under it",
            OnReopen = () => _workspace.Reopen([e]),
            TreeText = below == 0 ? null : below == 1 ? "Reopen with the one under it" : $"Reopen with the {below} under it",
            TreeTooltip = "Reopen it and every session listed under it, each in its old place in the tree",
            OnTree = below == 0 ? null : () => _workspace.Reopen(subtree),
            ForgetTooltip = below == 0
                ? "Remove it from Agmen's history. The agent keeps its conversation."
                : $"Remove it and the {below} under it from Agmen's history. The agents keep their conversations.",
            OnForget = () => Forget(title, subtree),
        });
        foreach (var child in node.Children) AddNode(rows, child, depth + 1, underOpen: false);
    }

    /// <summary>Where it ran, when it closed, and how it stood to the session above it.</summary>
    private string DetailOf(HistoryTree.Node node, AgentKind agent, bool underOpen)
    {
        var e = node.Entry;
        var parts = new List<string> { e.Primary ? $"{AgentProfiles.DisplayName(agent)}, reads and directs your sessions" : e.Cwd };
        if (node.Parent is { } above)
            parts.Add(node.ClosedWithParent
                ? $"closed with {WorkspaceWindow.TitleOf(above.Entry)}"
                : $"closed {Ago(e.ClosedAt.LocalDateTime)}, before {WorkspaceWindow.TitleOf(above.Entry)}");
        else
        {
            parts.Add($"closed {Ago(e.ClosedAt.LocalDateTime)}");
            if (!underOpen && e.ParentId is not null && e.ParentTitle is { Length: > 0 } was) parts.Add($"was under {was}");
        }
        // A tab that switched agents keeps its place, and its earlier conversation comes here.
        if (_workspace.Tabs.Any(t => t.Id == e.TabId)) parts.Add("its tab runs another conversation now");
        return string.Join("   ·   ", parts);
    }

    private Row FoundRow(FoundSession f)
    {
        var title = TitleOf(f);
        return new Row
        {
            Agent = f.Agent,
            Folder = f.Cwd,
            Title = title,
            Detail = $"{f.Cwd}   ·   active {Ago(f.LastActive)}",
            Tooltip = $"{AgentProfiles.DisplayName(f.Agent)} session {f.SessionId}\n{f.Cwd}",
            SearchText = $"{title} {f.Cwd} {AgentProfiles.DisplayName(f.Agent)} {AgentProfiles.ShortName(f.Agent)}",
            ReopenTooltip = "Continue its conversation in a new tab",
            OnReopen = () => _workspace.Reopen(f),
        };
    }

    private void ApplyFilter()
    {
        var terms = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Matches(Row r) => terms.All(t => r.SearchText.Contains(t, StringComparison.OrdinalIgnoreCase));
        var shown = _groups.Where(g => terms.Length == 0 || g.Rows.Any(Matches)).ToList();
        var closed = shown.Where(g => g.Closed).ToList();
        var found = shown.Where(g => !g.Closed).ToList();

        var rows = new List<Row>();
        if (closed.Count > 0)
        {
            rows.Add(Section("CLOSED IN AGMEN", "Each session sits under the one it was under. Reopening one with the sessions under it brings back the whole tree."));
            rows.AddRange(closed.SelectMany(g => g.Rows));
        }
        if (found.Count > 0)
        {
            rows.Add(Section("OTHER SESSIONS FROM THE PAST WEEK", "From each agent's own records, including sessions started outside Agmen. Each comes back as a top-level tab."));
            rows.AddRange(found.SelectMany(g => g.Rows));
        }
        ShowRows(rows);

        int trees = _groups.Count(g => g.Closed);
        int sessions = _groups.Where(g => g.Closed).Sum(g => g.Rows.Count(r => r.IsClosedSession));
        int others = _groups.Count(g => !g.Closed);
        int matching = closed.Sum(g => g.Rows.Count(r => r.IsClosedSession)) + found.Count;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = terms.Length > 0 ? "No sessions match."
            : _searching ? "Looking through each agent's sessions…"
            : "Nothing to reopen yet. Sessions you close show up here, each under the session it was under.";

        var status = new List<string>();
        if (terms.Length > 0) status.Add($"{matching} of {sessions + others} sessions match");
        if (sessions > 0) status.Add($"{Sessions(sessions, "closed session")} in {Sessions(trees, "tree")}");
        if (others > 0) status.Add($"{Sessions(others, "other session")} from the past week");
        if (_searching) status.Add("looking through each agent's sessions…");
        if (rows.Count > 0) status.Add("double-click a session to reopen it");
        Status.Text = string.Join("   ·   ", status);
    }

    /// <summary>Show the rows, keeping the place scrolled to, so a refresh doesn't jump back to the top.</summary>
    private void ShowRows(List<Row> rows)
    {
        var scroller = Descendant<ScrollViewer>(Rows);
        double offset = scroller?.VerticalOffset ?? 0;
        Rows.ItemsSource = rows;
        if (scroller is not null && offset > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => scroller.ScrollToVerticalOffset(offset));
    }

    private static Row Section(string title, string detail) => new() { IsSection = true, Title = title, Detail = detail };

    private void Forget(string title, List<HistoryEntry> subtree)
    {
        if (subtree.Count > 1 && MessageBox.Show(Window.GetWindow(this)!,
                $"Forget {title} and the {subtree.Count - 1} under it?\n\nThey leave Agmen's history. The agents keep the conversations.",
                "Forget sessions", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SessionHistory.Forget(subtree);
    }

    // ----------------------------------------------------------- input

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnReopen(object sender, RoutedEventArgs e) => Act(sender, r => r.OnReopen);
    private void OnReopenTree(object sender, RoutedEventArgs e) => Act(sender, r => r.OnTree);
    private void OnForget(object sender, RoutedEventArgs e) => Act(sender, r => r.OnForget);
    private void OnGoTo(object sender, RoutedEventArgs e) => Act(sender, r => r.OnGoTo);

    private static void Act(object sender, Func<Row, Action?> pick)
    {
        if ((sender as FrameworkElement)?.DataContext is Row row) pick(row)?.Invoke();
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // A double-click on one of the row's buttons or links is that button's or link's business.
        for (var d = e.OriginalSource as DependencyObject; d is not null;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Button or System.Windows.Documents.Hyperlink) return;
        if (e.OriginalSource is FrameworkElement { DataContext: Row row }) (row.OnReopen ?? row.OnGoTo)?.Invoke();
    }

    private void OnRowsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Rows.SelectedItem is not Row row) return;
        e.Handled = true;
        (row.OnReopen ?? row.OnGoTo)?.Invoke();
    }

    /// <summary>Esc clears the filter, then goes back to the session that was showing.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (Search.Text.Length > 0) Search.Clear();
        else _workspace.HideHistory();
    }

    // ----------------------------------------------------------- helpers

    /// <summary>A session found in an agent's records is titled by its first prompt, else by its folder.</summary>
    private static string TitleOf(FoundSession f)
    {
        var title = Regex.Replace(f.Title, @"\s+", " ").Trim();
        if (title.Length == 0) title = Path.GetFileName(f.Cwd.TrimEnd('\\', '/'));
        return title.Length > 100 ? title[..99] + "…" : title;
    }

    private static string Sessions(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static string Ago(DateTime when)
    {
        var age = DateTime.Now - when;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (when.Date == DateTime.Today) return $"today {when:HH:mm}";
        if (when.Date == DateTime.Today.AddDays(-1)) return $"yesterday {when:HH:mm}";
        if (age < TimeSpan.FromDays(7)) return $"{when:ddd HH:mm}";
        return $"{when:MMM d}";
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private static readonly Brush PrimaryBrush = Frozen(0xB1, 0x8C, 0xFF);
    private static readonly Brush TextBrush = Frozen(0xEC, 0xEC, 0xF1);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>One line of the page: a section heading, a session, or an open session that closed ones can go back under.</summary>
    private sealed class Row
    {
        public bool IsSection { get; init; }
        public bool IsOpenParent { get; init; }
        public bool IsClosedSession { get; init; }
        public bool Primary { get; init; }
        public AgentKind? Agent { get; init; }
        /// <summary>The session's folder, which a relative path in its text is taken from.</summary>
        public string? Folder { get; init; }
        public int Depth { get; init; }
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string? Note { get; init; }
        public string Tooltip { get; init; } = "";
        public string SearchText { get; init; } = "";
        public string? ReopenTooltip { get; init; }
        public string? TreeText { get; init; }
        public string? TreeTooltip { get; init; }
        public string? ForgetTooltip { get; init; }
        public Action? OnReopen { get; init; }
        public Action? OnTree { get; init; }
        public Action? OnForget { get; init; }
        public Action? OnGoTo { get; init; }

        public bool Selectable => !IsSection;
        public Thickness RowMargin => IsSection ? new Thickness(0, 14, 0, 2) : new Thickness(Depth * 26, Depth == 0 ? 8 : 4, 0, 0);
        public Visibility SectionVisibility => Show(IsSection);
        public Visibility CardVisibility => Show(!IsSection);
        public Visibility DetailVisibility => Show(Detail.Length > 0);
        public Visibility ChildMarkVisibility => Show(Depth > 0);
        public Visibility BadgeVisibility => Show(Agent is not null);
        public Visibility NoteVisibility => Show(!string.IsNullOrEmpty(Note));
        public Visibility ReopenVisibility => Show(OnReopen is not null);
        public Visibility TreeVisibility => Show(OnTree is not null && TreeText is not null);
        public Visibility ForgetVisibility => Show(OnForget is not null);
        public Visibility GoToVisibility => Show(OnGoTo is not null);
        public string AgentLabel => Agent is { } a ? AgentProfiles.ShortName(a) : "";
        public Brush? AgentBrush => Agent is { } a ? AgentProfiles.BadgeBrush(a) : null;
        public Brush TitleBrush => Primary ? PrimaryBrush : TextBrush;

        private static Visibility Show(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }
}
