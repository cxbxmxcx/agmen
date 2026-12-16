using System.IO;
using System.Windows;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Models;
using Agmen.Services;

namespace Agmen;

/// <summary>
/// The History tab: the sessions closed here, each in the tree it came from, and each agent's
/// other recent sessions. It takes the terminal's place while it is selected. Reopening a session
/// continues its conversation in a tab; reopening one with the sessions under it brings its whole
/// tree back, each session under its old parent.
/// </summary>
public partial class WorkspaceWindow
{
    private bool _historyShown;
    /// <summary>The session that was showing before the History tab, to go back to.</summary>
    private HostedTab? _beforeHistory;
    private List<HistoryEntry>? _historyCache;

    /// <summary>Whether the History tab is showing in place of a session.</summary>
    public bool HistoryShown => _historyShown;

    /// <summary>Agmen's history as last read. It is read again whenever it changes.</summary>
    internal IReadOnlyList<HistoryEntry> HistoryEntries => _historyCache ??= SessionHistory.Load();

    private void InitHistory()
    {
        HistoryPage.Attach(this);
        SessionHistory.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            _historyCache = null;
            if (_historyShown) HistoryPage.RequestRefresh();
            UpdateChrome();
        });
        // A session opened or closed while History shows can change what it lists.
        _tabs.CollectionChanged += (_, _) => { if (_historyShown) HistoryPage.RequestRefresh(); };
    }

    /// <summary>Bring the workspace forward with the History tab selected, as the tray and the ↻ menu do.</summary>
    public void ShowHistory()
    {
        ShowWorkspace();
        SelectHistory();
    }

    /// <summary>Select the History tab, from the sidebar or Ctrl+Shift+H, without bringing the window forward.</summary>
    internal void SelectHistory()
    {
        if (_workflowShown)
        {
            var before = _beforeWorkflow;
            LeaveWorkflow();
            _beforeHistory = before;
        }
        if (!_historyShown)
        {
            _historyShown = true;
            _beforeHistory = SelectedTab ?? _beforeHistory;
            // The History tab is the selected tab now: no terminal shows, and no session's shortcuts apply.
            TabList.SelectedItem = null;
            HistoryPage.Visibility = Visibility.Visible;
        }
        _historyCache = null;
        HistoryPage.Reload();
        UpdateChrome();
        HistoryPage.FocusSearch();
    }

    /// <summary>Go back from the History tab to the session that was showing before it.</summary>
    public void HideHistory()
    {
        if (!_historyShown) return;
        var back = _beforeHistory is { HiddenByCollapse: false } before && _tabs.Contains(before)
            ? before : _tabs.FirstOrDefault(t => !t.HiddenByCollapse);
        LeaveHistory();
        if (back is not null) Select(back);
        UpdateChrome();
        FocusSelectedTerminalSoon();
    }

    /// <summary>A session is selected, so the History tab gives way to it.</summary>
    private void LeaveHistory()
    {
        _historyShown = false;
        _beforeHistory = null;
        HistoryPage.Visibility = Visibility.Collapsed;
    }

    private void ToggleHistory()
    {
        if (_historyShown) HideHistory();
        else SelectHistory();
    }

    private void OnHistoryTabClick(object sender, RoutedEventArgs e) => ToggleHistory();

    private void OnEmptyHistoryClick(object sender, RoutedEventArgs e) => SelectHistory();

    /// <summary>The History tab in the sidebar: selected or not, and how many closed sessions it holds.</summary>
    private void UpdateHistoryTab()
    {
        HistoryTab.Tag = _historyShown ? "selected" : null;
        int closed = HistoryEntries.Count(e => AgentProfiles.Parse(e.Agent) is { } a && TabFor(a, e) is null);
        HistoryTabCount.Text = closed == 0 ? "" : closed.ToString();
        HistoryTab.ToolTip = (closed == 0 ? "No closed sessions yet." : $"{closed} closed session{(closed == 1 ? "" : "s")} to reopen.")
            + " The sessions you closed, each under the session it was under, and each agent's other recent sessions. Ctrl+Shift+H";
    }

    // ----------------------------------------------------------- reopening

    /// <summary>
    /// Reopen sessions from the history, parents before their children, each under its old parent
    /// when that is open, so a tree comes back as it was. A conversation already open is just
    /// shown, and a primary comes back as the primary. More than a handful at once asks first.
    /// </summary>
    public void Reopen(IReadOnlyList<HistoryEntry> entries)
    {
        int closed = entries.Count(e => AgentProfiles.Parse(e.Agent) is { } a && TabFor(a, e) is null);
        if (closed > OpenWithoutAsking
            && !Confirm($"Reopen {closed} sessions?\n\nEach one starts its own agent process.", "Reopen sessions")) return;
        foreach (var agent in entries.Select(e => AgentProfiles.Parse(e.Agent)).OfType<AgentKind>().Distinct()) OfferConnect(agent);
        var live = SessionMonitor.LiveSessionIds();
        var ids = new Dictionary<Guid, Guid>();   // a closed tab's id, and the id of the tab it reopened as
        var reopened = new List<HistoryEntry>();
        HostedTab? first = null;
        foreach (var e in entries)
        {
            if (AgentProfiles.Parse(e.Agent) is not { } agent) continue;
            if (TabFor(agent, e) is { } open)
            {
                ids[e.TabId] = open.Id;
                first ??= open;
                continue;
            }
            string? problem = !AgentProfiles.IsInstalled(agent) ? $"{AgentProfiles.DisplayName(agent)} isn't installed"
                : !e.Primary && !Directory.Exists(e.Cwd) ? $"its folder is gone: {e.Cwd}"
                : agent == AgentKind.Claude && live.Contains(e.SessionId) ? "its conversation is open in another window"
                : null;
            if (problem is not null)
            {
                Notice($"Can't reopen {TitleOf(e)}: {problem}.");
                continue;
            }
            if (e.Primary)
            {
                var (primary, came) = ReopenPrimary(e, agent, reopened.Count);
                if (primary is null) continue;
                ids[e.TabId] = primary.Id;
                first ??= primary;
                if (came) reopened.Add(e);
                continue;
            }
            Guid? parent = e.ParentId is not { } p ? null
                : ids.TryGetValue(p, out var reopenedAs) ? reopenedAs
                : _tabs.Any(t => t.Id == p) ? p : null;
            // The old id, unless a tab has it again, so the sessions that were under it can find it.
            var nativeId = string.IsNullOrEmpty(e.SessionId) ? null : e.SessionId;
            var tab = new HostedTab(e.Cwd, nativeId, _tabs.Any(t => t.Id == e.TabId) ? null : e.TabId, e.Title,
                                    TabCategories.Parse(e.Category), agent: agent)
                { ParentId = parent, HandoffId = e.HandoffId ?? HandoffForNative(agent, nativeId) };
            if (nativeId is null && e.HandoffId.HasValue) tab.InitialPrompt = HandoffPrompt(e.HandoffId);
            if (e.Note is { Length: > 0 } note) tab.Note = note;
            ids[e.TabId] = tab.Id;
            AddTab(tab, select: false);
            ScheduleStart(tab, reopened.Count);
            first ??= tab;
            reopened.Add(e);
        }
        SessionHistory.Forget(reopened);
        // Selecting it leaves the History tab, so the reopened session is what shows, ready to type into.
        if (first is not null) Select(first);
    }

    /// <summary>
    /// A closed primary comes back as the primary, on its conversation and with its old id, so the
    /// sessions that were under it go back under it. While another primary is open, that one stays
    /// and the sessions go under it instead.
    /// </summary>
    private (HostedTab? Tab, bool Reopened) ReopenPrimary(HistoryEntry e, AgentKind agent, int index)
    {
        if (Primary is { } open)
        {
            Notice("Another primary session is open, so the sessions that were under the closed one go under it.");
            return (open, false);
        }
        if (!PrimaryCanRun(agent)) return (null, false);
        var nativeId = string.IsNullOrEmpty(e.SessionId) ? null : e.SessionId;
        var tab = NewPrimaryTab(agent, nativeId, _tabs.Any(t => t.Id == e.TabId) ? Guid.NewGuid() : e.TabId);
        tab.HandoffId = e.HandoffId ?? HandoffForNative(agent, nativeId);
        if (nativeId is null && e.HandoffId.HasValue) tab.InitialPrompt = HandoffPrompt(e.HandoffId);
        _state.PrimaryAgent = AgentProfiles.Id(agent);
        AddTab(tab, select: false);
        ScheduleStart(tab, index);
        Log.Write($"primary: reopened from the history as {AgentProfiles.DisplayName(agent)}");
        return (tab, true);
    }

    /// <summary>Resume a session found in an agent's own records, in a new top-level tab.</summary>
    public void Reopen(FoundSession found)
    {
        if (TabFor(found.Agent, found.SessionId) is { } open) Select(open);
        else if (!AgentProfiles.IsInstalled(found.Agent))
        {
            Notice($"{AgentProfiles.DisplayName(found.Agent)} isn't installed.");
            return;
        }
        else if (found.Agent == AgentKind.Claude) OpenResume(new[] { new RestoreService.Entry(found.SessionId, found.Cwd, found.Title) });
        else OpenResumed(found.Agent, found.Cwd, found.SessionId);
    }

    /// <summary>How a closed session is named to the user.</summary>
    internal static string TitleOf(HistoryEntry e) => e.Primary ? "the primary session" : e.Title;
}
