using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Agmen.Agents;
using Agmen.Hosting;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using Orientation = System.Windows.Controls.Orientation;

namespace Agmen;

/// <summary>
/// The status bar under the selected session, and the Details drawer it opens: what the session
/// is doing and waiting on, what still runs under it, its queued messages and its settings. A
/// session's own turn can be over while sessions it started still work, so the bar says both.
/// </summary>
public partial class WorkspaceWindow
{
    private string? _detailsSignature;

    private void UpdateStatusBar(HostedTab? tab)
    {
        StatusBar.Visibility = tab is null ? Visibility.Collapsed : Visibility.Visible;
        if (tab is null)
        {
            DetailsPanel.Visibility = Visibility.Collapsed;
            DetailsButton.Content = "▴  Details";
            return;
        }

        var line = StatusLine.Inlines;
        line.Clear();
        void Add(string text, Brush? brush = null, bool strong = false)
        {
            if (line.Count > 0) line.Add(new Run("   ·   "));
            var run = new Run(text);
            if (brush is not null) run.Foreground = brush;
            if (strong) run.FontWeight = FontWeights.SemiBold;
            line.Add(run);
        }

        var amber = (Brush)FindResource("AccentBusy");
        // Ctrl held over a link in the terminal: what a click would open comes first.
        if (_linkHint is { } hint && _linkHintTab == tab) Add(hint, LinkText.LinkBrush, strong: true);
        if (!tab.IsRunning) Add(tab.StatusText);
        else if (tab.IsBusy) Add("working", amber, strong: true);
        else if (tab.IsWaiting) Add("needs you", WaitingBrush, strong: true);
        else if (tab.IsBackground) Add(tab.WorksForParent ? "work still running" : "your turn, work still running", ActivityBrush, strong: true);
        else Add(tab.WorksForParent ? "idle" : "your turn", (Brush)FindResource("TextPrimary"), strong: true);
        if (tab.MessageNotSent) Add("message not sent", NotSentBrush, strong: true);
        if (tab.ActivityDetail.Length > 0) Add(tab.ActivityDetail, ActivityBrush);
        if (tab.HasQueued) Add($"✉ {tab.QueuedCount} queued");
        Add(SettingsText(tab));
        if (tab.Session?.ContextText is { } context) Add(context);
        if (tab.IsRunning && tab.LastActivityAt is { } at) Add($"active {Ago(at)}");

        PressEnterButton.Visibility = tab.MessageNotSent ? Visibility.Visible : Visibility.Collapsed;
        if (DetailsPanel.Visibility == Visibility.Visible) ShowDetails(tab);
    }

    private void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        bool open = DetailsPanel.Visibility != Visibility.Visible;
        DetailsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = open ? "▾  Details" : "▴  Details";
        _detailsSignature = null;
        UpdateChrome();
    }

    private void OnPressEnterClick(object sender, RoutedEventArgs e)
    {
        SelectedTab?.PressEnter();
        UpdateChrome();
    }

    /// <summary>The agent, its model and effort, and its permission mode.</summary>
    private static string SettingsText(HostedTab tab)
    {
        var text = new StringBuilder(AgentProfiles.DisplayName(tab.Agent));
        if (tab.Session?.ModelText is { Length: > 0 } model) text.Append(" · ").Append(model);
        if (tab.EffortText is { Length: > 0 } effort) text.Append(" · effort ").Append(effort);
        // Only its first letter, so an agent's name in it keeps its capital.
        var permissions = tab.PermissionLabel;
        text.Append(" · permissions: ").Append(char.ToLowerInvariant(permissions[0])).Append(permissions, 1, permissions.Length - 1);
        return text.ToString();
    }

    /// <summary>Who or what the session is waiting on, in one sentence.</summary>
    private static string WaitingOn(HostedTab tab)
    {
        string text;
        if (tab.State is TabState.Pending or TabState.Starting) text = "Agmen: the session is starting.";
        else if (tab.IsEnded) text = "Nothing: the session has ended. Resume brings it back.";
        else if (tab.IsWaiting) text = "You: it is asking you something in its tab, such as an approval or a question.";
        else if (tab.MessageNotSent) text = "You: a message Agmen typed in is waiting in its prompt. Press Enter sends it.";
        else if (tab.IsBusy) text = "The agent: it is working on a turn.";
        else if (tab.IsBackground)
        {
            var work = new List<string>();
            int running = tab.BelowWorking + tab.BelowStarting;
            if (running > 0) work.Add($"{running} session{(running == 1 ? "" : "s")} below still at work");
            if (tab.BelowWaiting > 0) work.Add($"{tab.BelowWaiting} below waiting on you");
            if (tab.HasBackgroundCommand) work.Add("a command it left running in the background");
            text = $"Work it started: {string.Join(", ", work)}. It takes messages meanwhile.";
        }
        else if (tab.BelowWaiting > 0) text = $"You, in a session below: {SessionActivity.Below(0, 0, tab.BelowWaiting)}.";
        else if (tab.WorksForParent) text = "Its parent, which gave it its last work and follows up on it. It takes messages from you too.";
        else text = "You: it is your turn.";
        if (tab.HasQueued) text += $" {tab.QueuedCount} queued message{(tab.QueuedCount == 1 ? "" : "s")}: {tab.HoldReason}.";
        return text;
    }

    private void ShowDetails(HostedTab tab)
    {
        var below = DescendantsOf(tab).ToList();
        var turns = tab.Agent != AgentKind.Claude ? Agents.StateOf(tab.Id)?.TurnsCompleted : null;
        // Rebuilt only when something shown changes, so a click on one of its buttons isn't lost.
        var signature = string.Join("|", new[]
        {
            tab.Id.ToString(), WaitingOn(tab), SettingsText(tab), tab.SessionId ?? "", tab.BranchText, tab.ToolsMissing ?? "",
            tab.Session?.Info.Version ?? "", turns?.ToString() ?? "", tab.StartedAt.ToString("O"),
        }.Concat(below.Select(t => $"{t.Id}:{t.DisplayTitle}:{t.StatusText}"))
         .Concat(tab.Queued.Select(m => $"{m.Origin}:{m.QueuedAt:O}:{Ago(m.QueuedAt)}")));
        if (signature == _detailsSignature) return;
        _detailsSignature = signature;

        DetailsGrid.RowDefinitions.Clear();
        DetailsGrid.Children.Clear();
        AddDetail("Waiting on", Text(WaitingOn(tab)));

        if (below.Count > 0)
        {
            var list = new StackPanel();
            foreach (var t in below)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                var go = Button("Go to", () => Select(t));
                DockPanel.SetDock(go, Dock.Right);
                row.Children.Add(go);
                var depth = Depth(t, tab);
                row.Children.Add(Text($"{new string(' ', 2 * (depth - 1))}{t.DisplayTitle} — {AgentProfiles.DisplayName(t.Agent)} · {t.StatusText}",
                    t.IsBusy ? (Brush)FindResource("AccentBusy") : t.IsWaiting ? WaitingBrush : null));
                list.Children.Add(row);
            }
            AddDetail("Sessions below", list);
        }

        if (tab.Queued.Count > 0)
        {
            var list = new StackPanel();
            foreach (var m in tab.Queued)
                list.Children.Add(Linked($"from {m.Origin} · {Ago(m.QueuedAt)} · {Preview(m.Text)}", tab.Cwd));
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            actions.Children.Add(Button("Type the next one now", () =>
            {
                if (!tab.TryDeliver(force: true)) Notice($"Not yet: {tab.HoldReason}.");
            }));
            actions.Children.Add(Button("Discard queued messages", () => Notice($"Discarded {tab.ClearQueue()} queued message(s).")));
            list.Children.Add(actions);
            AddDetail("Queue", list);
        }

        var session = new StackPanel();
        var version = tab.Session?.Info.Version is { Length: > 0 } v ? " " + v : "";
        session.Children.Add(Text(SettingsText(tab).Replace(AgentProfiles.DisplayName(tab.Agent), AgentProfiles.DisplayName(tab.Agent) + version)));
        session.Children.Add(Linked(tab.Cwd + (tab.BranchText.Length > 0 ? $" · {tab.BranchText}" : ""), tab.Cwd));
        var since = tab.StartedAt.Date == DateTime.Today ? tab.StartedAt.ToString("HH:mm") : tab.StartedAt.ToString("MMM d, HH:mm");
        session.Children.Add(Text($"started {since}" + (turns is { } n ? $" · {n} turn{(n == 1 ? "" : "s")}" : "")
            + (tab.HasToolsMissing ? " · no Agmen tools" : " · Agmen tools connected")));
        if (tab.SessionId is { Length: > 0 } id)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Text($"session {id}"));
            row.Children.Add(Button("Copy", () => { try { Clipboard.SetText(id); Notice("Copied the session id."); } catch (Exception) { } }));
            session.Children.Add(row);
        }
        AddDetail("Session", session);
    }

    private int Depth(HostedTab tab, HostedTab root)
    {
        int depth = 0;
        for (var t = tab; t is not null && t != root && depth < 8; t = ParentOf(t)) depth++;
        return Math.Max(depth, 1);
    }

    private void AddDetail(string label, UIElement content)
    {
        int row = DetailsGrid.RowDefinitions.Count;
        DetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var name = new TextBlock
        {
            Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 16, 4),
            Foreground = (Brush)FindResource("TextSecondary"),
        };
        Grid.SetRow(name, row);
        DetailsGrid.Children.Add(name);
        if (content is FrameworkElement element) element.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(content, row);
        Grid.SetColumn(content, 1);
        DetailsGrid.Children.Add(content);
    }

    private TextBlock Text(string text, Brush? brush = null) => new()
    {
        Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Foreground = brush ?? (Brush)FindResource("TextPrimary"),
    };

    /// <summary>Text whose paths and web addresses can be clicked, a relative path taken from the folder.</summary>
    private TextBlock Linked(string text, string folder)
    {
        var block = Text("");
        LinkText.SetFolder(block, folder);
        LinkText.SetText(block, text);
        return block;
    }

    private Button Button(string text, Action click)
    {
        var button = new Button
        {
            Content = text, Style = (Style)FindResource("GlyphButton"), Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => { click(); _detailsSignature = null; UpdateChrome(); };
        return button;
    }

    private static string Preview(string text)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 90 ? flat : flat[..87] + "…";
    }

    private static string Ago(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span < TimeSpan.FromSeconds(5)) return "just now";
        if (span < TimeSpan.FromMinutes(1)) return $"{(int)span.TotalSeconds}s ago";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes}m ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours}h ago";
        return $"{(int)span.TotalDays}d ago";
    }

    private static readonly Brush WaitingBrush = Frozen(0x6C, 0x9D, 0xF2);
    private static readonly Brush ActivityBrush = Frozen(0xE8, 0xC0, 0x7A);
    private static readonly Brush NotSentBrush = Frozen(0xFF, 0x9F, 0x5A);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
