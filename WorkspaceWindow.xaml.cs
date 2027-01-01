using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Orchestration;
using Agmen.Models;
using Agmen.Services;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Agmen;

/// <summary>
/// The tabbed workspace. Every Claude Code session Agmen starts lives here,
/// one terminal per tab, with the session cards serving as a vertical tab strip.
/// </summary>
public partial class WorkspaceWindow : Window
{
    private const int HotkeyId = 0xC1AE;
    private const int WM_KEYDOWN = 0x0100, WM_HOTKEY = 0x0312;
    private const int VK_TAB = 0x09, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
    private const int VK_LEFT = 0x25, VK_DOWN = 0x28, VK_0 = 0x30, VK_4 = 0x34;
    private const int VK_C = 0x43, VK_H = 0x48, VK_R = 0x52, VK_T = 0x54, VK_V = 0x56, VK_W = 0x57;
    /// <summary>Opening more tabs than this at once asks first: each one is its own Claude process.</summary>
    private const int OpenWithoutAsking = 6;

    private readonly ObservableCollection<HostedTab> _tabs = new();
    private readonly WorkspaceState _state;
    private readonly DispatcherTimer _saveTimer;
    private DateTime _noticeUntil = DateTime.MinValue;
    private bool _allowClose;
    private bool _backgroundNoticeShown;

    /// <summary>A session finished, needs input, or ended while the workspace was not in front.</summary>
    public event Action<HostedTab, string>? Attention;
    /// <summary>A message for the tray, e.g. that sessions keep running after the window is closed.</summary>
    public event Action<string>? BackgroundNotice;

    public WorkspaceWindow()
    {
        InitializeComponent();
        DarkFrame.Apply(this, System.Windows.Media.Color.FromRgb(0x15, 0x15, 0x1C));
        Title = AppPaths.WorkspaceTitle;
        TabList.ItemsSource = _tabs;
        TabList.ContextMenu = BuildTabMenu();
        _state = WorkspaceStore.Load();
        ApplyBounds(_state.Bounds);
        InitPrimary();
        InitHistory();
        InitPlugin();
        RestoreFlows();
        FlowPage.Attach(this);
        InspectorPage.Attach(this);
        InitLinks();
        InitMailbox();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };

        ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
        Activated += (_, _) =>
        {
            if (SelectedTab is { } t) t.NeedsAttention = false;
            // If the window first appeared without focus, e.g. at sign-in while you were busy elsewhere,
            // no control has keyboard focus yet. Coming forward should always mean typing reaches Claude.
            FocusSelectedTerminalSoon();
        };
        LocationChanged += (_, _) => RequestSave();
        SizeChanged += (_, _) => RequestSave();
        Closing += OnClosing;
        new WindowInteropHelper(this).EnsureHandle();   // so the hotkey works before the window is first shown
        UpdateChrome();
    }

    public IReadOnlyList<HostedTab> Tabs => _tabs;
    public HostedTab? SelectedTab => TabList.SelectedItem as HostedTab;
    /// <summary>Follows the sessions of Codex and Antigravity tabs.</summary>
    public AgentMonitor Agents { get; } = new();

    public bool Notifications
    {
        get => _state.Notifications;
        set { _state.Notifications = value; RequestSave(); }
    }

    // ----------------------------------------------------------- showing

    public void ShowWorkspace()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        FocusSelectedTerminalSoon();
    }

    public bool IsHostedPid(int pid) => pid > 0 && _tabs.Any(t => t.Pid == pid && t.IsRunning);

    public bool HasSession(string? sessionId) => _tabs.Any(t => Same(t.SessionId, sessionId));

    /// <summary>Bring the tab running this process to the front. False if it is not hosted here.</summary>
    public bool FocusPid(int pid)
    {
        var tab = _tabs.FirstOrDefault(t => t.Pid == pid && pid > 0);
        if (tab is null) return false;
        FocusTab(tab);
        return true;
    }

    public void FocusTab(HostedTab tab)
    {
        if (!_tabs.Contains(tab)) return;
        Select(tab);
        ShowWorkspace();
    }

    /// <summary>The color code of the tab running this process, for the session panel.</summary>
    public TabCategory CategoryOfPid(int pid) =>
        pid > 0 ? _tabs.FirstOrDefault(t => t.Pid == pid && t.IsRunning)?.Category ?? TabCategory.None : TabCategory.None;

    public void SetCategory(HostedTab tab, TabCategory category)
    {
        if (tab.Category == category || tab.IsPrimary) return;
        tab.Category = category;
        Log.Write($"color code: {tab.Title} -> {category}");
        UpdateChrome();
        RequestSave();
    }

    /// <summary>Set the primary's one-line summary on a tab's card; null clears it.</summary>
    public void SetNote(HostedTab tab, string? note)
    {
        tab.Note = note ?? "";
        UpdateChrome();
        RequestSave();
    }

    // ----------------------------------------------------------- opening

    /// <summary>
    /// Start a brand-new session of an agent in a folder, optionally with a first message and a
    /// session name. The primary opens tabs in the background so the user's view stays put.
    /// </summary>
    public HostedTab? OpenNew(string cwd, string? initialPrompt = null, bool select = true, string? name = null,
                              AgentKind agent = AgentKind.Claude)
    {
        if (!Directory.Exists(cwd))
        {
            Notice($"Folder not found: {cwd}");
            return null;
        }
        OfferConnect(agent);
        var tab = new HostedTab(cwd, sessionId: null, knownTitle: name, agent: agent) { InitialPrompt = initialPrompt, LaunchName = name };
        AddTab(tab, select);
        StartTab(tab);
        return tab;
    }

    /// <summary>Open what a start of Agmen asked for on its command line.</summary>
    internal void Open(IReadOnlyList<OpenRequest> requests)
    {
        foreach (var request in requests)
        {
            if (request.Folder is { } folder) OpenNew(folder, agent: AgentProfiles.Parse(request.Agent) ?? AgentKind.Claude);
            else if (request.Resume is { } id)
            {
                if (RestoreService.FindSession(id) is { } entry) OpenResume([entry]);
                else Notice($"There's no Claude Code conversation with the id {id}.");
            }
        }
    }

    /// <summary>Resume a Codex or Antigravity conversation in a new tab.</summary>
    public HostedTab? OpenResumed(AgentKind agent, string cwd, string sessionId, bool select = true)
    {
        if (TabFor(agent, sessionId) is { } open)
        {
            if (select) Select(open);
            return open;
        }
        if (WorkspaceSessions.Current.OtherOwner(agent, sessionId) is { } owner)
        {
            Notice($"Open the '{owner}' workspace to resume this conversation.");
            return null;
        }
        if (!Directory.Exists(cwd))
        {
            Notice($"Folder not found: {cwd}");
            return null;
        }
        OfferConnect(agent);
        var tab = new HostedTab(cwd, sessionId, agent: agent) { HandoffId = HandoffForNative(agent, sessionId) };
        AddTab(tab, select);
        StartTab(tab);
        return tab;
    }

    /// <summary>
    /// Resume conversations as tabs. A conversation already open here is selected
    /// instead, and one running in another window is skipped, so no conversation
    /// is ever live twice. Returns how many tabs were opened or restarted.
    /// </summary>
    public int OpenResume(IEnumerable<RestoreService.Entry> entries, bool select = true)
    {
        var live = SessionMonitor.LiveSessionIds();
        var toOpen = new List<RestoreService.Entry>();
        int restarted = 0, alreadyHere = 0, elsewhere = 0, missing = 0, otherWorkspace = 0;
        HostedTab? focus = null;

        foreach (var e in entries.DistinctBy(x => x.SessionId, StringComparer.OrdinalIgnoreCase))
        {
            if (WorkspaceSessions.Current.OtherOwner(AgentKind.Claude, e.SessionId) != null) { otherWorkspace++; continue; }
            var existing = TabFor(AgentKind.Claude, e.SessionId);
            if (existing is not null)
            {
                focus ??= existing;
                if (existing.IsEnded && !live.Contains(e.SessionId)) { StartTab(existing); restarted++; }
                else alreadyHere++;
                continue;
            }
            if (live.Contains(e.SessionId)) { elsewhere++; continue; }
            if (!Directory.Exists(e.Cwd)) { missing++; continue; }
            toOpen.Add(e);
        }

        if (toOpen.Count > OpenWithoutAsking &&
            !Confirm($"Open {toOpen.Count} sessions as tabs?\n\nEach one starts its own Claude Code process.", "Open sessions", "Open"))
            return restarted;

        int index = 0;
        foreach (var e in toOpen)
        {
            var tab = new HostedTab(e.Cwd, e.SessionId, knownTitle: e.Name) { HandoffId = HandoffForNative(AgentKind.Claude, e.SessionId) };
            AddTab(tab, select: false);
            ScheduleStart(tab, index++);
            focus ??= tab;
        }
        if (focus is not null && select) Select(focus);

        var parts = new List<string>();
        if (toOpen.Count + restarted > 0) parts.Add($"opened {toOpen.Count + restarted}");
        if (alreadyHere > 0) parts.Add($"{alreadyHere} already open here");
        if (elsewhere > 0) parts.Add($"{elsewhere} running in another window");
        if (otherWorkspace > 0) parts.Add($"{otherWorkspace} belonging to another workspace");
        if (missing > 0) parts.Add($"{missing} with a missing folder");
        if (parts.Count > 0) Notice(string.Join(" · ", parts));
        return toOpen.Count + restarted;
    }

    /// <summary>The tab that has this conversation open, if any.</summary>
    public HostedTab? TabFor(AgentKind agent, string sessionId) =>
        string.IsNullOrEmpty(sessionId) ? null : _tabs.FirstOrDefault(t => t.Agent == agent && Same(t.SessionId, sessionId));

    private Guid? HandoffForNative(AgentKind agent, string? sessionId, HostedTab? caller = null) =>
        _state.HandoffForNative(agent, sessionId, caller);

    private void RememberNativeHandoff(HostedTab tab) => _state.RememberNativeHandoff(tab);

    internal HostedTab? TabFor(AgentKind agent, HistoryEntry entry) =>
        string.IsNullOrEmpty(entry.SessionId)
            ? _tabs.FirstOrDefault(t => t.Id == entry.TabId && t.Agent == agent && t.HandoffId == entry.HandoffId)
            : TabFor(agent, entry.SessionId);

    /// <summary>Reopen CLI sessions whose transcripts were active within the window.</summary>
    public int OpenRecent(TimeSpan window)
    {
        var entries = RecentWorkspaceSessions(window).Select(r => r.Entry).ToList();
        if (entries.Count == 0)
        {
            Notice("No sessions were active in that period.");
            return 0;
        }
        return OpenResume(entries);
    }

    /// <summary>
    /// Reopen the tabs from the last run, resuming each conversation. Tabs whose session
    /// the user had exited stay closed until resumed by hand; ones now running elsewhere
    /// are left alone, and ones whose folder is gone say so. Returns how many tabs came back.
    /// </summary>
    public int RestoreSavedTabs()
    {
        if (_state.Tabs.Count == 0) return 0;
        var live = SessionMonitor.LiveSessionIds();
        int started = 0;
        var unsupported = new List<SavedTab>();
        foreach (var saved in _state.Tabs)
        {
            if (saved.IsPrimary && Primary is not null) continue;   // only ever one primary
            if (TabFromSaved(saved) is not { } tab)
            {
                unsupported.Add(saved);
                continue;
            }
            if (tab.IsPrimary) _tabs.Insert(0, tab);
            else _tabs.Add(tab);
            // Only Claude Code keeps a registry that says whether a conversation is open somewhere else.
            if (tab.Agent == AgentKind.Claude && saved.SessionId is not null && live.Contains(saved.SessionId))
                tab.MarkEnded("open in another window");
            else if (saved.Ended)
                tab.MarkEnded(null);
            else
                ScheduleStart(tab, started++);
        }
        // Now that every session is there: a step's line needs the session that holds its workflow.
        foreach (var tab in _tabs) ShowRole(tab);
        ReorderTree();
        RefreshTree();
        var selected = _tabs.FirstOrDefault(t => t.Id == _state.Selected && !t.HiddenByCollapse) ?? _tabs.FirstOrDefault();
        if (selected is not null) Select(selected);
        UpdateChrome();
        Log.Write($"restore: {_tabs.Count} tabs, {started} resuming");
        SetAside(unsupported);
        return _tabs.Count;
    }

    /// <summary>
    /// Saved sessions of an agent this version doesn't run, such as Kimi Code after 0.5.2, can't
    /// open. They go into history.json, and the user is told once: the agent has their conversations.
    /// </summary>
    private void SetAside(IReadOnlyCollection<SavedTab> unsupported)
    {
        if (unsupported.Count == 0) return;
        SessionHistory.Record(unsupported.Where(t => t.SessionId is not null || t.HandoffId.HasValue)
            .Select(t => new HistoryEntry(t.Id, t.Agent!, t.Cwd, t.SessionId ?? "", t.Title ?? "", DateTimeOffset.Now,
                                          t.ParentId, TitleOf(t.ParentId), t.Category, t.Note, t.HandoffId, t.IsPrimary)).ToList());
        foreach (var t in unsupported) Log.Write($"restore: this version doesn't run {t.Agent}, so its session {t.SessionId} in {t.Cwd} stays closed");
        var agents = string.Join(" or ", unsupported.Select(t => AgentProfiles.Retired(t.Agent) ?? t.Agent).Distinct());
        var names = string.Join(", ", unsupported.Select(t => t.IsPrimary ? "the primary" : $"'{t.Title}'"));
        var text = $"This version of Agmen doesn't run {agents}, so {names} stayed closed. {agents} still has the conversation{(unsupported.Count == 1 ? "" : "s")}.";
        Notice(text);
        BackgroundNotice?.Invoke(text);

        string? TitleOf(Guid? id) => TabById(id ?? Guid.Empty)?.Title ?? unsupported.FirstOrDefault(t => t.Id == id)?.Title;
    }

    /// <summary>
    /// A session as it was saved, ready to start: in this workspace's last run, or brought from
    /// another workspace. Null when this version doesn't run its agent.
    /// </summary>
    private HostedTab? TabFromSaved(SavedTab saved)
    {
        if (AgentProfiles.OfSaved(saved.Agent) is not { } agent) return null;
        var tab = saved.IsPrimary
            ? NewPrimaryTab(agent, saved.SessionId, saved.Id)
            : new HostedTab(saved.Cwd, saved.SessionId, saved.Id, saved.Title, TabCategories.Parse(saved.Category), agent: agent);
        tab.Note = saved.Note ?? "";
        tab.HandoffId = saved.HandoffId ?? HandoffForNative(agent, saved.SessionId);
        if (saved.HandoffId.HasValue && saved.SessionId is null) tab.InitialPrompt = HandoffPrompt(saved.HandoffId);
        tab.ParentId = saved.IsPrimary ? null : saved.ParentId;
        tab.IsCollapsed = saved.Collapsed;
        tab.LaunchModel = saved.Model;
        tab.LaunchEffort = saved.Effort;
        tab.PluginRole = saved.Role;
        tab.FilesHiddenUpTo = saved.FilesHiddenUpTo;
        (tab.FlowHost, tab.FlowNode) = (saved.FlowHost, saved.FlowNode);
        tab.WorksForParent = saved.WorksForParent;
        return tab;
    }

    /// <summary>The agent last picked for a new session; Ctrl+Shift+T starts it again.</summary>
    public AgentKind LastAgent => AgentProfiles.Parse(_state.LastAgent) ?? AgentKind.Claude;

    /// <summary>Pick a folder, then start a new session of the agent there; the agent defaults to the last one picked.</summary>
    public void NewSessionDialog(AgentKind? agent = null)
    {
        var chosen = agent ?? LastAgent;
        if (!AgentProfiles.IsInstalled(chosen))
        {
            Notice($"{AgentProfiles.DisplayName(chosen)} isn't installed.");
            return;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = $"Choose a folder for the new {AgentProfiles.DisplayName(chosen)} session",
            InitialDirectory = SelectedTab?.Cwd ?? _state.LastFolder
                               ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        bool? picked = IsVisible ? dialog.ShowDialog(this) : dialog.ShowDialog();
        if (picked != true) return;
        _state.LastFolder = dialog.FolderName;
        _state.LastAgent = AgentProfiles.Id(chosen);
        OpenNew(dialog.FolderName, agent: chosen);
        ShowWorkspace();
    }

    private bool _connectOffered;

    /// <summary>
    /// Open the Connect agents window when an agent that needs it isn't connected, once per run
    /// of Agmen, so an Antigravity session never starts without its tools unnoticed. A session
    /// loads its tools only when it starts, so this comes before the session does.
    /// </summary>
    public void OfferConnect(AgentKind agent)
    {
        if (_connectOffered || !AgentConnect.NeededFor(agent)) return;
        if (AgentConnect.Current is not (AgentConnect.State.NotConnected or AgentConnect.State.ConnectedElsewhere
            or AgentConnect.State.Incomplete)) return;
        _connectOffered = true;
        RunConnect($"{AgentProfiles.DisplayName(agent)} isn't connected to Agmen yet, so its sessions can't use "
                   + "Agmen's tools: they can't start children or report to a parent. Its tabs can't show when it's working either.");
    }

    /// <summary>A menu of the agents to start, for the + button, the tray and a tab's "New session in this folder".</summary>
    public ContextMenu AgentMenu(Action<AgentKind> start, bool withConnect)
    {
        var menu = new ContextMenu();
        foreach (var agent in AgentProfiles.All)
        {
            var a = agent;
            bool installed = AgentProfiles.IsInstalled(a);
            var item = new MenuItem
            {
                Header = installed ? AgentProfiles.DisplayName(a) : $"{AgentProfiles.DisplayName(a)} (not installed)",
                IsEnabled = installed,
                FontWeight = a == LastAgent ? FontWeights.SemiBold : FontWeights.Normal,
                Icon = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = AgentProfiles.BadgeBrush(a) },
            };
            item.Click += (_, _) => start(a);
            menu.Items.Add(item);
        }
        if (withConnect)
        {
            menu.Items.Add(new Separator());
            var settings = new MenuItem { Header = "Agent settings…" };
            settings.Click += (_, _) => ShowAgentSettings();
            menu.Items.Add(settings);
            var connect = new MenuItem { Header = "Connect agents…" };
            connect.Click += (_, _) => ShowConnect();
            menu.Items.Add(connect);
            var primaryAs = new MenuItem { Header = "Run the primary session as" };
            foreach (var item in PrimaryAgentItems()) primaryAs.Items.Add(item);
            menu.Items.Add(primaryAs);
        }
        return menu;
    }

    /// <summary>The window where the user connects Antigravity to Agmen.</summary>
    public void ShowConnect() => RunConnect(null);

    /// <summary>The window for each agent's model, effort and permissions, then the restarts that make them count.</summary>
    public void ShowAgentSettings()
    {
        var window = new AgentSettingsWindow();
        if (IsVisible) window.Owner = this;
        window.ShowDialog();
        // A running session keeps the settings it started with until it restarts.
        var affected = _tabs.Where(t => window.Changed.Contains(t.Agent) && t.State is TabState.Running or TabState.Starting).ToList();
        if (affected.Count == 0) return;
        var question = affected.Count == 1
            ? $"Restart '{affected[0].Title}' now, so it uses the new settings?\n\nIt keeps its conversation."
            : $"Restart the {affected.Count} running sessions of {(window.Changed.Count == 1 ? "that agent" : "those agents")} now, "
              + "so they use the new settings?\n\nEach keeps its conversation.";
        if (Confirm(question, "Agent settings", "Restart", "Not now")) RestartTabs(affected);
    }

    private void RunConnect(string? reason)
    {
        var before = _tabs.Where(t => t.State is TabState.Running or TabState.Starting && AgentConnect.NeededFor(t.Agent)).ToList();
        var window = new ConnectWindow(reason);
        if (IsVisible) window.Owner = this;
        window.ShowDialog();

        // A session loads its tools when it starts, so tabs already running need a restart to get them.
        var stale = before.Where(t => _tabs.Contains(t) && !AgentConnect.NeededFor(t.Agent)).ToList();
        if (stale.Count == 0) return;
        // Connected now, but these sessions started without the tools and keep running that way until restarted.
        foreach (var t in stale)
            t.ToolsMissing = $"{AgentProfiles.DisplayName(t.Agent)} is connected now, but this session started before that. Restart it to get Agmen's tools.";
        var names = string.Join(", ", stale.Select(t => $"'{t.Title}'"));
        if (Confirm($"Restart {names} now to get Agmen's tools?\n\n"
                    + $"{(stale.Count == 1 ? "It started before its agent was" : "They started before their agents were")} connected.",
                "Connect agents", "Restart", "Not now"))
            RestartTabs(stale);
    }

    // ----------------------------------------------------------- tab plumbing

    internal void AddTab(HostedTab tab, bool select)
    {
        _tabs.Add(tab);
        ReorderTree();
        RefreshTree();
        if (select) Select(tab);
        UpdateChrome();
        RequestSave();
    }

    private void Select(HostedTab tab)
    {
        TabList.SelectedItem = tab;
        TabList.ScrollIntoView(tab);
    }

    /// <summary>Start, or restart, the tab's agent process in a fresh terminal control.</summary>
    private void StartTab(HostedTab tab)
    {
        var watch = Stopwatch.StartNew();
        // Such as a worktree that was removed, or a drive that isn't plugged in. The session keeps its place for when it's back.
        if (!tab.IsPrimary && !Directory.Exists(tab.Cwd))
        {
            tab.MarkEnded("its folder is gone");
            Notice($"Can't start '{tab.Title}': its folder is gone: {tab.Cwd}");
            UpdateChrome();
            RequestSave();
            return;
        }
        tab.ReleaseTerminal();
        try { PrepareAgent(tab); }
        catch (Exception ex)
        {
            Log.Write($"tab {tab.Title}: couldn't prepare the agent configuration: {ex.Message}");
            if (tab.HandoffId.HasValue)
            {
                tab.MarkEnded("Could not prepare Agmen's tools for the handoff");
                Notice($"Couldn't start {tab.Title}: {ex.Message}");
                UpdateChrome();
                RequestSave();
                return;
            }
            if (tab.IsPrimary) Notice("Couldn't prepare the primary session's folder. See the log.");
        }
        // Antigravity gets Agmen's tools only when connected to this copy. A session that starts
        // without them says so on its card, however it was started.
        tab.ToolsMissing = AgentConnect.ToolsMissingReason(tab.Agent);
        if (tab.ToolsMissing is { } missing) Log.Write($"tab {tab.Title}: starting without Agmen's tools: {missing}");
        long prepared = watch.ElapsedMilliseconds;
        if (tab.Start() is not null) AttachTerminal(tab);
        UpdateChrome();
        RequestSave();
        if (watch.ElapsedMilliseconds > 400)
            Log.Write($"tab {tab.Title}: starting took {watch.ElapsedMilliseconds} ms (setup {prepared} ms)");
    }

    private void PrepareAgent(HostedTab tab)
    {
        PrepareFlow(tab);
        if (tab.HandoffId.HasValue) RequireHandoffTarget(tab.Agent, tab.Cwd);
        if (tab.IsPrimary) tab.ExtraArgs = Agmen.Orchestration.PrimarySetup.Prepare(tab.Agent, ActivePlugin);
        else if (tab.Agent == AgentKind.Claude)
            tab.ExtraArgs =
            [
                .. tab.Limits is { } limits ? Flows.FlowLimits.Claude(limits) : [],
                "--allowedTools", "mcp__agmen", "--mcp-config", ToolServer.ClaudeConfigFile(),
                "--append-system-prompt", AgentGuide.Text,
            ];
    }

    private void AttachTerminal(HostedTab tab)
    {
        var ctl = tab.Terminal!;
        // Hidden background terminals keep their real size for the pseudo-console.
        ctl.Visibility = tab == SelectedTab && tab.ShowsTerminal ? Visibility.Visible : Visibility.Hidden;
        TerminalHost.Children.Add(ctl);
        if (tab.ShowsBoth) PlaceBoth();
        if (tab == SelectedTab) FocusSelectedTerminalSoon();
    }

    /// <summary>Stagger restores so a dozen Claude processes do not all start in the same instant.</summary>
    private async void ScheduleStart(HostedTab tab, int index)
    {
        if (index > 0) await Task.Delay(index * 700);
        if (_tabs.Contains(tab) && tab.Terminal is null && tab.State == TabState.Pending) StartTab(tab);
    }

    /// <summary>
    /// Stop the agents and start them again on the same conversations, for a session that is
    /// stuck or one that should pick up new settings, such as Agmen's tools after Connect. One
    /// question covers any that are working, and the starts are staggered. A session Agmen
    /// hasn't learned the id of starts fresh.
    /// </summary>
    public void RestartTabs(IReadOnlyCollection<HostedTab> tabs)
    {
        var live = tabs.Where(t => t.State is TabState.Running or TabState.Starting).ToList();
        if (live.Count == 0) return;
        var working = live.Where(t => t.IsBusy).ToList();
        if (working.Count > 0)
        {
            var question = $"{Names(working)} {(working.Count == 1 ? "is" : "are")} still working. Restart anyway?\n\n"
                           + $"That stops {(working.Count == 1 ? "its current turn" : "their current turns")}.";
            if (!Confirm(question, "Restart", "Restart")) return;
        }
        var unknown = live.Where(t => t.SessionId is null).ToList();
        if (unknown.Count > 0)
            Notice(unknown.Count == 1
                ? $"Agmen doesn't know {unknown[0].Title}'s conversation yet, so it starts a new one."
                : $"Agmen doesn't know the conversations of {Names(unknown)} yet, so they start new ones.");
        for (int i = 0; i < live.Count; i++) ScheduleRestart(live[i], i);

        static string Names(List<HostedTab> list) => string.Join(", ", list.Select(t => $"'{t.Title}'"));
    }

    private async void ScheduleRestart(HostedTab tab, int index)
    {
        if (index > 0) await Task.Delay(index * 700);
        if (!_tabs.Contains(tab) || tab.State is not (TabState.Running or TabState.Starting)) return;
        Log.Write($"tab {tab.Title}: restarting");
        var tellParent = NoteForParent(tab, $"The user restarted {Orchestrator.NameOf(tab)}", stays: true);
        // The conversation must not be open in the old process and the new one at once.
        if (!await tab.StopForRestartAsync(TimeSpan.FromSeconds(5)))
        {
            Notice($"Couldn't confirm '{tab.Title}' stopped. Check the session before restarting it.");
            return;
        }
        if (!_tabs.Contains(tab)) return;
        StartTab(tab);
        tellParent?.Invoke();
    }

    /// <summary>
    /// Stop an Antigravity session that agy won't run as the agmen agent, and start it again as
    /// agy's default agent, which has the same tools and Agmen's.
    /// </summary>
    private async void RestartAsDefaultAgent(HostedTab tab)
    {
        Log.Write($"tab {tab.Title}: Antigravity refused the agmen agent, so the session starts again as its default agent");
        Notice($"Antigravity refused Agmen's agent, so '{tab.Title}' starts again as its default agent. Update Agmen if this keeps happening.");
        await tab.StopForRestartAsync(TimeSpan.FromSeconds(5));
        if (_tabs.Contains(tab)) StartTab(tab);
    }

    /// <summary>Restart the selected session if it is running, or resume it if it has ended.</summary>
    private void RestartOrResume(HostedTab tab)
    {
        if (tab.IsEnded) ResumeTab(tab);
        else RestartTabs(new[] { tab });
    }

    public void ResumeTab(HostedTab tab)
    {
        if (!tab.IsEnded) return;
        if (tab.Agent == AgentKind.Claude && tab.SessionId is not null && SessionMonitor.LiveSessionIds().Contains(tab.SessionId))
        {
            Notice("That conversation is open in another window. Close it there, then resume it here.");
            return;
        }
        StartTab(tab);
    }

    /// <summary>Close a session, and with it every session under it: its children, theirs, and so on.</summary>
    public void CloseTab(HostedTab tab)
    {
        var below = DescendantsOf(tab).ToList();
        int working = below.Prepend(tab).Count(t => t.IsBusy);
        string? question;
        if (tab.IsPrimary)
            question = "Close the primary session?\n\nStart it again with ★ to pick up the same conversation."
                       + (below.Count == 0 ? "" : below.Count == 1 ? "\n\nThe session under it closes too." : $"\n\nThe {below.Count} sessions under it close too.");
        else if (below.Count > 0)
            question = $"Close '{tab.Title}' and the {Sessions(below.Count)} under it?"
                       + (working == 0 ? "" : $"\n\n{working} of them {(working == 1 ? "is" : "are")} still working.")
                       + "\n\nTheir conversations are saved, so you can resume them later.";
        else question = tab.IsBusy
            ? $"'{tab.Title}' is still working. Close it anyway?\n\nThe conversation is saved, so you can resume it later."
            : null;
        if (question is not null && !Confirm(question, tab.IsPrimary ? "Close the primary session" : "Close tab", "Close")) return;
        if (tab.IsPrimary) RememberPrimarySession(tab);
        // Before the processes stop: a session that hasn't been matched yet still says which it is.
        foreach (var t in below.Prepend(tab)) t.LearnSessionId();

        // A closed session's workflow is kept for when it comes back, with its run paused.
        foreach (var t in below.Prepend(tab))
            if (FlowOf(t.Id) is { } flow) new Flows.FlowEngine(flow).AfterRestart();

        // Closed sessions go into the history with their place in the tree, to be reopened later:
        // the primary too, so it can come back with the sessions under it.
        var closed = below.Prepend(tab).Where(t => t.SessionId is not null || t.HandoffId.HasValue)
            .Select(t => new HistoryEntry(t.Id, AgentProfiles.Id(t.Agent), t.Cwd, t.SessionId ?? "", t.Title, DateTimeOffset.Now,
                                          t.ParentId, ParentOf(t)?.Title, t.HasCategory ? t.Category.ToString() : null,
                                          t.HasNote ? t.Note : null, t.HandoffId, t.IsPrimary))
            .ToList();
        var tellParent = NoteForParent(tab, $"The user closed {Orchestrator.NameOf(tab)}");
        var parent = ParentOf(tab);
        int index = _tabs.IndexOf(tab);
        // The deepest sessions go first, so none is left without its parent even for a moment.
        foreach (var t in Enumerable.Reverse(below)) Remove(t);
        Remove(tab);
        ReorderTree();
        RefreshTree();
        // The primary hears once: that the stage is finished without this session, or that this session is gone.
        if (!LanesClosed(below.Prepend(tab)) || parent != Primary) tellParent?.Invoke();
        // Closing a card from the sidebar while History shows leaves History showing.
        var next = _tabs.Skip(Math.Min(index, Math.Max(0, _tabs.Count - 1))).Concat(_tabs.Reverse()).FirstOrDefault(t => !t.HiddenByCollapse);
        if (next is not null && !PageShown) Select(next);
        UpdateChrome();
        RequestSave();
        SessionHistory.Record(closed);

        void Remove(HostedTab t)
        {
            RememberNativeHandoff(t);
            t.ReleaseTerminal();
            _tabs.Remove(t);
            Log.Write($"closed tab {t.Title} ({t.SessionId})");
        }

        static string Sessions(int n) => n == 1 ? "session" : $"{n} sessions";
    }

    /// <summary>Ctrl+Tab and Ctrl+Shift+Tab step through the cards that are showing, skipping folded ones.</summary>
    private void CycleTab(int direction)
    {
        if (_historyShown || _workflowShown)
        {
            if (_historyShown) HideHistory();
            else HideWorkflow();
            return;
        }
        var visible = _tabs.Where(t => !t.HiddenByCollapse).ToList();
        if (visible.Count == 0) return;
        int current = SelectedTab is { } s ? Math.Max(0, visible.IndexOf(s)) : 0;
        Select(visible[((current + direction) % visible.Count + visible.Count) % visible.Count]);
    }

    private void FocusSelectedTerminalSoon() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsActive || SelectedTab is not { } tab) return;
            if (tab.ShowsTerminal) tab.Terminal?.Focus();
            else if (SidePage(tab) is { IsKeyboardFocusWithin: false } page) page.Focus();
        });

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = SelectedTab;
        if (selected is not null && PageShown) LeavePages();
        ShowSelected();
        if (selected is not null && IsActive) selected.NeedsAttention = false;
        UpdateChrome();
        RequestSave();
        // A right-click selects the card for its menu; moving focus then would close the menu.
        if (Mouse.RightButton != MouseButtonState.Pressed) FocusSelectedTerminalSoon();
    }

    // ----------------------------------------------------------- polling and alerts

    /// <summary>
    /// The tabs whose agent the agent monitor follows, for the background poll. Claude tabs are
    /// matched to Claude Code's own registry instead.
    /// </summary>
    public List<AgentTabRef> AgentTabRefs() =>
        _tabs.Where(t => t.Agent != AgentKind.Claude && t.State is TabState.Starting or TabState.Running)
             .Select(t => t.AgentRef()).ToList();

    internal static List<RestoreService.RecentSession> RecentWorkspaceSessions(TimeSpan window)
    {
        var scope = WorkspaceSessions.Current;
        return RestoreService.RecentFromTranscripts(window, id => scope.Visible(AgentKind.Claude, id));
    }

    /// <summary>The transcript the inspector reads, or none when the agent hasn't written one or it isn't this workspace's.</summary>
    internal string? InspectTranscript(HostedTab tab)
    {
        try { return HandoffTranscript(tab); }
        catch (InvalidOperationException) { return null; }
    }

    private string? HandoffTranscript(HostedTab tab)
    {
        // SessionId here comes from a matched Claude registry entry, an explicit resume or a turn
        // hook. A guessed same-folder session cannot set it.
        var state = Agents.StateOf(tab.Id);
        if (state?.StartedAt != tab.StartedAt || state.Agent != tab.Agent) state = null;
        string? id = state?.SessionId ?? tab.SessionId;
        if (id != null && !WorkspaceSessions.Current.Visible(tab.Agent, id))
            throw new InvalidOperationException("The conversation has not been associated with this workspace.");
        string? path = state?.Transcript ?? (id == tab.SessionId ? tab.ConfirmedTranscript : null);
        if (path is null && id is not null)
            path = tab.Agent switch
            {
                AgentKind.Claude => RestoreService.FindTranscriptPath(id, tab.Cwd),
                AgentKind.Codex => AgentMonitor.FindCodexFile(id),
                AgentKind.Antigravity => AgentMonitor.AntigravityTranscript(id),
                _ => null
            };
        if (path != null && File.Exists(path)) return path;
        if (path == null && id == null && !tab.HasConversationInput && !tab.IsBusy
            && tab.Session?.Info.OutputTokens is not > 0 && state?.TurnsCompleted is not > 0) return null;
        if (tab.Agent == AgentKind.Claude && id != null && tab.ResumeId == null && !tab.HasConversationInput
            && tab.IsRunning && !tab.IsBusy && tab.Session?.Info.LastActivity == null) return null;
        throw new InvalidOperationException($"The recorded {AgentProfiles.DisplayName(tab.Agent)} conversation isn't available for this tab yet. Let the agent finish a turn and try again.");
    }

    /// <summary>
    /// Called after every poll: match Claude tabs to their registry entries by process id and
    /// the other tabs to what the agent monitor found, follow status changes, and raise an
    /// alert when an agent hands the turn back while the user is looking elsewhere.
    /// </summary>
    public void UpdateFromSnapshot(IReadOnlyList<SessionInfo> snapshot, IReadOnlyDictionary<Guid, SessionInfo>? agentInfos = null)
    {
        LastSnapshot = snapshot;
        var byPid = new Dictionary<int, SessionInfo>();
        foreach (var s in snapshot)
            if (s.Pid > 0) byPid.TryAdd(s.Pid, s);

        bool changed = false;
        long maxOutput = 1;
        foreach (var tab in _tabs.ToList())
        {
            var idBefore = tab.SessionId;
            var stateBefore = tab.State;
            string? alert = tab.Poll() ? "ended" : null;
            // agy refuses to run the agmen agent in this new session: start it again as agy's default agent.
            if (tab.Agent == AgentKind.Antigravity && Agents.AgentRefused(tab.Id) && tab.TakeAgentRefusal())
            {
                RestartAsDefaultAgent(tab);
                continue;
            }
            SessionInfo? info = null;
            var currentPid = tab.CurrentPid;
            if (tab.Agent != AgentKind.Claude)
            {
                if (tab.IsRunning && currentPid > 0 && agentInfos is not null && agentInfos.TryGetValue(tab.Id, out var agentInfo)
                    && agentInfo.StartedAt.LocalDateTime == tab.StartedAt && agentInfo.Pid == currentPid
                    && agentInfo.Entrypoint == AgentProfiles.Id(tab.Agent)) info = agentInfo;
            }
            else if (tab.IsRunning && currentPid > 0) byPid.TryGetValue(currentPid, out info);
            if (info is not null)
            {
                var previousActivity = tab.Session?.Info.LastActivity;
                if (info.SessionId.Length > 0 && !Same(idBefore, info.SessionId)) tab.ConfirmedTranscript = null;
                alert ??= tab.UpdateFrom(info);
                var state = Agents.StateOf(tab.Id);
                tab.BindConfirmedSession(state);
                if (tab.Agent == AgentKind.Claude && info.SessionId.Length > 0 && tab.ConfirmedTranscript == null
                    && info.LastActivity != null && previousActivity != info.LastActivity)
                    tab.ConfirmedTranscript = RestoreService.FindTranscriptPath(info.SessionId, tab.Cwd);
                maxOutput = Math.Max(maxOutput, info.OutputTokens);
                // Typed text must reach the prompt, not a question whether to trust the folder.
                // Nor, for Codex, one of its startup questions, which it also asks when it resumes:
                // it starts Agmen's tool server only once it is past them.
                if (tab.Agent != AgentKind.Claude && !tab.AgentReady)
                    tab.AgentReady = (tab.Agent != AgentKind.Codex || tab.ToolServerSeen)
                                     && (state is { TurnsCompleted: > 0 } && state.StartedAt == tab.StartedAt
                                         || AgentMonitor.Trusts(tab.Agent, tab.Cwd));
            }
            else
            {
                tab.LearnSessionId();
                tab.Refresh();
            }
            if (tab.TakeTrustQuestion()) alert ??= "trust";
            if (!Same(idBefore, tab.SessionId) || stateBefore != tab.State) changed = true;
            // Not the user's turn while work the session started is still going on: sessions under
            // it, or a background command. The alert waits, and comes once all of that is done.
            (alert, var held) = SessionActivity.YourTurn(alert, tab.FinishHeld, RunningBelow(tab) || tab.HasBackgroundCommand,
                tab.IsBusy, tab.IsRunning, tab.IsWaiting);
            tab.FinishHeld = held;

            if (alert is not null && !(IsActive && tab == SelectedTab))
            {
                tab.Flag(alert);
                if (!IsActive)
                {
                    Flash();
                    Attention?.Invoke(tab, alert);
                }
            }
        }
        foreach (var tab in _tabs)
        {
            tab.Session?.SetOutputScale(maxOutput);
            var below = DescendantsOf(tab).ToList();
            tab.SetBelow(below.Count(t => t.IsBusy), below.Count(t => t.State == TabState.Starting), below.Count(t => t.IsWaiting));
            tab.RefreshBadge(workGoesOn: tab.IsBusy || RunningBelow(tab) || tab.HasBackgroundCommand, inView: IsActive && tab == SelectedTab);
        }
        if (changed) RequestSave();
        FlowTick();
        MemoryTick();
        PumpMessages();
        UpdateChrome();
    }

    /// <summary>Whether a session under this one is starting or working.</summary>
    private bool RunningBelow(HostedTab tab) => DescendantsOf(tab).Any(t => t.IsBusy || t.State == TabState.Starting);

    private void UpdateChrome()
    {
        var tab = SelectedTab;
        EmptyState.Visibility = _tabs.Count == 0 && !PageShown ? Visibility.Visible : Visibility.Collapsed;
        UpdateFooter();
        UpdateHistoryTab();
        UpdateWorkflowTab();
        UpdateFiles(PageShown || tab is { ShowsTerminal: false } ? null : tab);
        UpdateFlowButtons(PageShown ? null : tab);
        if (_workflowShown)
        {
            HeaderTitle.Text = Run?.Title ?? ActivePlugin?.Name ?? "Workflow";
            HeaderTitle.Foreground = TabCategories.DefaultText;
            HeaderCategory.Visibility = Visibility.Collapsed;
            SetHeaderDetail(ActivePlugin is { } p ? $"{p.Label} workflow   ·   Esc goes back" : "", null);
            AgentButton.Visibility = RestartButton.Visibility = CloseTabButton.Visibility = Visibility.Collapsed;
            UpdateStatusBar(null);
            return;
        }
        if (_historyShown)
        {
            HeaderTitle.Text = "Session history";
            HeaderTitle.Foreground = TabCategories.DefaultText;
            HeaderCategory.Visibility = Visibility.Collapsed;
            SetHeaderDetail("Reopen a session to continue its conversation   ·   Esc or Ctrl+Shift+H goes back", null);
            AgentButton.Visibility = RestartButton.Visibility = CloseTabButton.Visibility = Visibility.Collapsed;
            UpdateStatusBar(null);
            return;
        }
        CloseTabButton.Visibility = Visibility.Visible;
        CloseTabButton.IsEnabled = tab is not null;
        AgentButton.Visibility = tab is null ? Visibility.Collapsed : Visibility.Visible;
        if (tab is not null) AgentButton.Content = $"{AgentProfiles.DisplayName(tab.Agent)}  ▾";
        // One button: Resume for a session that has ended, Restart for one that is running.
        RestartButton.Visibility = tab is { IsEnded: true } or { State: TabState.Running or TabState.Starting }
            ? Visibility.Visible : Visibility.Collapsed;
        RestartButton.Content = tab is { IsEnded: true } ? "↻  Resume" : "↻  Restart";
        RestartButton.ToolTip = tab is { IsEnded: true }
            ? "Start the agent again in this tab, continuing the same conversation (Ctrl+Shift+R)"
            : "Stop the agent and start it again, continuing the same conversation (Ctrl+Shift+R)";

        HeaderTitle.Foreground = tab?.TitleBrush ?? TabCategories.DefaultText;
        if (tab is { HasCategory: true })
        {
            HeaderCategory.Background = tab.CategoryBrush;
            HeaderCategoryText.Text = tab.CategoryLabel;
            HeaderCategory.Visibility = Visibility.Visible;
        }
        else HeaderCategory.Visibility = Visibility.Collapsed;

        if (tab is null)
        {
            HeaderTitle.Text = AppPaths.WorkspaceTitle;
            SetHeaderDetail("Ctrl+Shift+T new session   ·   Ctrl+Tab next tab", null);
        }
        else
        {
            HeaderTitle.Text = tab.IsPrimary ? "Primary session" : tab.Title;
            var parts = new List<string>();
            // First, so a long folder path can't push it out of view.
            if (tab.HasToolsMissing) parts.Add("no Agmen tools");
            parts.AddRange(new[]
            {
                tab.IsPrimary ? $"{AgentProfiles.DisplayName(tab.Agent)}, reads and directs your sessions" : $"{AgentProfiles.DisplayName(tab.Agent)} in {tab.Cwd}",
                tab.StatusText,
            });
            if (tab.MessageNotSent) parts.Add("message not sent: Press Enter, at the bottom, sends it");
            if (tab.ActivityDetail.Length > 0) parts.Add(tab.ActivityDetail);
            if (tab.ParentTitle is { } parentTitle) parts.Add($"child of {parentTitle}");
            if (tab.HasChildren) parts.Add($"{tab.ChildCount} child session{(tab.ChildCount == 1 ? "" : "s")}");
            if (!string.IsNullOrEmpty(tab.BranchText)) parts.Add(tab.BranchText);
            if (tab.HasNote) parts.Add(tab.Note);
            if (tab.HasQueued) parts.Add($"{tab.QueuedCount} queued: {tab.HoldReason}");
            SetHeaderDetail(string.Join("   ·   ", parts), tab.Cwd);
        }
        UpdateStatusBar(tab);
    }

    private void UpdateFooter()
    {
        if (DateTime.UtcNow <= _noticeUntil) return;
        int busy = _tabs.Count(t => t.IsBusy), ended = _tabs.Count(t => t.IsEnded);
        SidebarFooter.Text = _tabs.Count == 0
            ? "Ctrl+Shift+T starts a session"
            : $"{_tabs.Count} tab{(_tabs.Count == 1 ? "" : "s")} · {busy} working"
              + (ended > 0 ? $" · {ended} ended" : "") + " · Ctrl+Tab switches";
    }

    internal void Notice(string text)
    {
        SidebarFooter.Text = text;
        _noticeUntil = DateTime.UtcNow.AddSeconds(6);
        Log.Write("notice: " + text);
    }

    // ----------------------------------------------------------- keyboard

    /// <summary>
    /// Workspace shortcuts, and the clipboard behavior Windows Terminal users expect.
    /// Runs before the terminal sees the key, so handled keys never reach Claude.
    /// </summary>
    private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (handled) return;
        // Ctrl+click on a link in a terminal, and Ctrl held over one.
        if ((msg.message is WM_LBUTTONDOWN or WM_MOUSEMOVE or WM_KEYUP
             || msg.message == WM_KEYDOWN && (int)msg.wParam == VK_CONTROL) && OnLinkMessage(msg))
        {
            handled = true;
            return;
        }
        if (msg.message != WM_KEYDOWN || !IsActive) return;
        int vk = (int)msg.wParam;
        bool ctrl = Down(VK_CONTROL), shift = Down(VK_SHIFT), alt = Down(VK_MENU);
        var tab = SelectedTab;

        // Workspace shortcuts. These never reach Claude.
        if (ctrl && !alt)
        {
            if (vk == VK_TAB)   // Ctrl+Tab / Ctrl+Shift+Tab
            {
                CycleTab(shift ? -1 : 1);
                handled = true;
                return;
            }
            if (vk == VK_T && shift)   // Ctrl+Shift+T
            {
                handled = true;
                Dispatcher.InvokeAsync(() => NewSessionDialog());
                return;
            }
            if (vk == VK_R && shift && tab is not null)   // Ctrl+Shift+R restarts the session, or resumes it if it ended
            {
                handled = true;
                Dispatcher.InvokeAsync(() => RestartOrResume(tab));
                return;
            }
            if (vk == VK_H && shift)   // Ctrl+Shift+H shows the History tab, or goes back from it
            {
                handled = true;
                Dispatcher.InvokeAsync(ToggleHistory);
                return;
            }
            if (shift && vk >= VK_0 && vk <= VK_4 && tab is not null)   // Ctrl+Shift+1..4 color code, Ctrl+Shift+0 clears
            {
                SetCategory(tab, vk == VK_0 ? TabCategory.None : TabCategories.All[vk - VK_0 - 1]);
                handled = true;
                return;
            }
        }

        if (tab is null || !tab.OwnsWindow(msg.hwnd)) return;   // the rest only apply inside the terminal

        // WPF treats Tab and the arrow keys as focus navigation and would move focus out of
        // the terminal before it ever saw them, so Tab could not accept Claude's suggestions.
        // Hand those keys straight to the terminal window, exactly as Windows would have.
        if (!alt && ((vk == VK_TAB && !ctrl) || (vk >= VK_LEFT && vk <= VK_DOWN)))
        {
            tab.NoteUserKey(clearsInput: false);
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
            handled = true;
            return;
        }

        if (!ctrl || alt)
        {
            NoteTyping(tab, vk, newLine: shift || alt);
            return;
        }

        if (vk == VK_V)   // Ctrl+V / Ctrl+Shift+V paste text
        {
            tab.NoteUserKey(clearsInput: false);
            string? text = null;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
            catch (Exception) { /* clipboard busy */ }
            if (string.IsNullOrEmpty(text)) return;   // an image: let Claude paste it itself
            handled = tab.Paste(text);
        }
        else if (vk == VK_C)   // copy the terminal's own selection; plain Ctrl+C otherwise reaches Claude
        {
            var selection = tab.SelectedText;
            if (string.IsNullOrEmpty(selection))
            {
                if (shift) handled = true;
                else tab.NoteUserKey(clearsInput: true);   // Ctrl+C clears Claude's prompt
                return;
            }
            TrySetClipboard(selection);
            handled = true;
        }
        else NoteTyping(tab, vk, newLine: true);
    }

    /// <summary>
    /// Remember that the user may have text half-typed in this tab, so Agmen doesn't type a
    /// queued message into the middle of it. Enter sends what was typed, or runs a command such
    /// as /model, so the prompt is empty again; with Shift, Ctrl or Alt it only adds a line.
    /// Modifiers, Esc, Page Up and Down, Home and End, Insert and the function keys add no text.
    /// Whatever a key did, a held message still goes once the prompt is seen to be empty
    /// (<see cref="HostedTab.CheckDraft"/>).
    /// </summary>
    private static void NoteTyping(HostedTab tab, int vk, bool newLine)
    {
        if (vk is VK_SHIFT or VK_CONTROL or VK_MENU or 0x14 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5) or 0x1B
            or (>= 0x21 and <= 0x24) or 0x2D or (>= 0x70 and <= 0x87))
            return;
        bool submitted = vk == 0x0D && !newLine;
        tab.NoteUserKey(clearsInput: submitted, submitted: submitted);
    }

    // ----------------------------------------------------------- buttons and menus

    /// <summary>The + button offers every agent; the one picked last is in bold.</summary>
    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        var menu = AgentMenu(agent => NewSessionDialog(agent), withConnect: true);
        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>
    /// ★ shows the primary. With no primary yet and no agent chosen for it, it asks which agent
    /// should run it, when there is more than one to choose from.
    /// </summary>
    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (Primary is null && AgentProfiles.Parse(_state.PrimaryAgent) is null && AgentProfiles.All.Count(AgentProfiles.IsInstalled) > 1) ShowPrimaryMenu();
        else OpenPrimary();
    }

    private void OnPrimaryRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPrimaryMenu();
    }

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RecentButton, Placement = PlacementMode.Bottom };
        var history = new MenuItem { Header = "History", InputGestureText = "Ctrl+Shift+H" };
        history.Click += (_, _) => ShowHistory();
        menu.Items.Add(history);
        menu.Items.Add(new Separator());
        void Add(string header, TimeSpan window)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => OpenRecent(window);
            menu.Items.Add(item);
        }
        Add("Claude Code sessions active in the last hour", TimeSpan.FromHours(1));
        Add("Claude Code sessions active in the last 4 hours", TimeSpan.FromHours(4));
        Add("Claude Code sessions active in the last 24 hours", TimeSpan.FromHours(24));
        if (RestoreService.LoadSet() is { } set)
        {
            menu.Items.Add(new Separator());
            var item = new MenuItem { Header = $"Saved session set ({set.Entries.Count})" };
            item.Click += (_, _) => OpenResume(set.Entries);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is { } tab) RestartOrResume(tab);
    }

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is { } tab) CloseTab(tab);
    }

    private void OnCardCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is HostedTab tab) CloseTab(tab);
    }

    private ContextMenu BuildTabMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(object header, Action<HostedTab> action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => { if (SelectedTab is { } t) action(t); };
            menu.Items.Add(item);
            return item;
        }

        // Color code: what this session is working on.
        var colorItems = new List<(MenuItem Item, TabCategory Category)>();
        foreach (var category in TabCategories.All.Append(TabCategory.None))
        {
            var c = category;
            var item = Item(ColorHeader(c), t => SetCategory(t, c));
            int shortcut = c == TabCategory.None ? 0 : Array.IndexOf(TabCategories.All, c) + 1;
            item.InputGestureText = $"Ctrl+Shift+{shortcut}";
            colorItems.Add((item, c));
        }
        menu.Items.Add(new Separator());

        var resume = Item("Resume session", ResumeTab);
        resume.InputGestureText = "Ctrl+Shift+R";
        var restart = Item("Restart session", t => RestartTabs(new[] { t }));
        restart.InputGestureText = "Ctrl+Shift+R";
        restart.ToolTip = "Stop the agent and start it again, continuing the same conversation";
        var restartTree = Item("Restart it and the sessions under it", t => RestartTabs(DescendantsOf(t).Prepend(t).ToList()));
        var sameFolder = new MenuItem { Header = "New session in this folder" };
        foreach (var agent in AgentProfiles.All.Where(AgentProfiles.IsInstalled))
        {
            var a = agent;
            var item = new MenuItem { Header = AgentProfiles.DisplayName(a) };
            item.Click += (_, _) => { if (SelectedTab is { } t) OpenNew(t.Cwd, agent: a); };
            sameFolder.Items.Add(item);
        }
        menu.Items.Add(sameFolder);
        AddHandoffMenuItems(menu);
        AddSiblingSharingMenu(menu);
        AddTreeMenuItems(menu);
        AddTransferMenuItems(menu);
        Item("Working memory…", ShowMemory);
        Item("Inspect", t => ShowInspector(t, true));
        menu.Items.Add(new Separator());
        Item("Open folder in Explorer", t => OpenFolder(t.Cwd));
        var copyId = Item("Copy session ID", t => TrySetClipboard(t.SessionId ?? ""));
        var queueSeparator = new Separator();
        menu.Items.Add(queueSeparator);
        var deliver = Item("Type the queued message now", t =>
        {
            if (!t.TryDeliver(force: true)) Notice($"Not yet: {t.HoldReason}.");
        });
        var discard = Item("Discard queued messages", t => Notice($"Discarded {t.ClearQueue()} queued message(s)."));
        menu.Items.Add(new Separator());
        Item("Close tab", CloseTab);
        menu.Opened += (_, _) =>
        {
            var t = SelectedTab;
            foreach (var item in menu.Items.OfType<MenuItem>()) item.IsEnabled = t is not null;
            foreach (var (item, category) in colorItems)
            {
                item.IsChecked = t?.Category == category;
                item.IsEnabled = t is { IsPrimary: false };
            }
            resume.Visibility = t is { IsEnded: true } ? Visibility.Visible : Visibility.Collapsed;
            restart.Visibility = t is { IsEnded: true } ? Visibility.Collapsed : Visibility.Visible;
            restart.IsEnabled = t is { State: TabState.Running or TabState.Starting };
            restartTree.Visibility = t is not null && ChildrenOf(t).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            copyId.IsEnabled = t?.SessionId is not null;
            deliver.Visibility = discard.Visibility = queueSeparator.Visibility =
                t is { HasQueued: true } ? Visibility.Visible : Visibility.Collapsed;
        };
        return menu;
    }

    /// <summary>A menu header with a color swatch, so the menu itself shows the code.</summary>
    private static object ColorHeader(TabCategory category)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        panel.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 10,
            Height = 10,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = TabCategories.BrushFor(category) ?? System.Windows.Media.Brushes.Transparent,
            Stroke = System.Windows.Media.Brushes.Gray,
            StrokeThickness = category == TabCategory.None ? 1 : 0,
        });
        panel.Children.Add(new TextBlock { Text = TabCategories.MenuText(category), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write($"open folder failed: {ex.Message}"); }
    }

    private static void TrySetClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch (Exception) { /* clipboard busy */ }
    }

    private bool Confirm(string text, string caption, string yes, string no = "Cancel") => Ask.Confirm(this, text, caption, yes, no);

    // ----------------------------------------------------------- persistence and shutdown

    /// <summary>
    /// Give every new Claude conversation its session id from Claude Code's registry, without
    /// waiting for the session poll. Returns whether any tab learned one.
    /// </summary>
    internal bool LearnSessionIds()
    {
        bool learned = false;
        foreach (var tab in _tabs) learned |= tab.LearnSessionId();
        return learned;
    }

    internal void RequestSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Write the workspace now. Also used when Windows is logging off. Returns whether it was saved.</summary>
    public bool SaveNow()
    {
        _saveTimer.Stop();
        LearnSessionIds();
        foreach (var tab in _tabs) RememberNativeHandoff(tab);
        _state.Tabs = _tabs.Select(SavedOf).ToList();
        if (Primary is { } primary)
        {
            RememberPrimarySession(primary);
            _state.PrimaryAgent = AgentProfiles.Id(primary.Agent);
        }
        _state.Selected = (SelectedTab ?? _beforeHistory)?.Id;
        _state.Bounds = CaptureBounds();
        return WorkspaceStore.Save(_state);
    }

    private static SavedTab SavedOf(HostedTab t) => new(
        t.Id, t.Cwd, t.SessionId, t.IsPrimary ? null : t.Title, t.IsEnded, t.HasCategory ? t.Category.ToString() : null,
        t.IsPrimary, t.HasNote ? t.Note : null, t.Agent == AgentKind.Claude ? null : AgentProfiles.Id(t.Agent),
        t.ParentId, t.IsCollapsed, t.LaunchModel, t.LaunchEffort, t.HandoffId, t.PluginRole, t.FilesHiddenUpTo,
        t.FlowHost, t.FlowNode, t.WorksForParent);

    /// <summary>Exit path: save the tabs as they are, so the next start resumes them, then stop every session.</summary>
    public void ShutdownTabs()
    {
        SaveNow();
        foreach (var tab in _tabs) tab.ReleaseTerminal();
        Log.Write($"shutdown: stopped {_tabs.Count} tabs");
        ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
        _allowClose = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveNow();
        if (_allowClose) return;
        // Closing the window only hides it. Its sessions keep running, and alerts still arrive via the tray.
        e.Cancel = true;
        Hide();
        int running = _tabs.Count(t => t.IsRunning);
        if (running > 0 && !_backgroundNoticeShown)
        {
            _backgroundNoticeShown = true;
            BackgroundNotice?.Invoke(
                $"{running} session{(running == 1 ? " keeps" : "s keep")} running in the background. "
                + "Reopen the workspace from the tray icon. Exit stops them.");
        }
    }

    private void ApplyBounds(SavedBounds? b)
    {
        if (b is null || b.Width < 400 || b.Height < 300) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.Contains(new System.Windows.Point(b.Left + 60, b.Top + 30))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = b.Left;
        Top = b.Top;
        Width = b.Width;
        Height = b.Height;
        if (b.Maximized) WindowState = WindowState.Maximized;
    }

    private SavedBounds? CaptureBounds()
    {
        if (!IsLoaded) return _state.Bounds;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || double.IsNaN(r.Left) || double.IsNaN(r.Top)) return _state.Bounds;
        return new SavedBounds(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized);
    }

    // ----------------------------------------------------------- Win32

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!AppPaths.OwnsGlobalHotkeys) return;
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
        if (!RegisterHotKey(handle, HotkeyId, 0x2 | 0x1, VK_W)) Log.Write("Ctrl+Alt+W is taken by another app");
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            if (IsActive) WindowState = WindowState.Minimized;
            else ShowWorkspace();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Flash()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !IsVisible) return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = handle,
            dwFlags = 0x2 | 0xC,   // FLASHW_TRAY | FLASHW_TIMERNOFG: flash the taskbar button until the window comes forward
        };
        FlashWindowEx(ref info);
    }

    private static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Down(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")] private static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool TranslateMessage([In] ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage([In] ref MSG msg);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO info);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
