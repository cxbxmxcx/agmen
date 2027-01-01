using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Agmen.Agents;
using Agmen.Models;
using Agmen.Services;
using EasyWindowsTerminalControl;
using EasyWindowsTerminalControl.Internals;
using Microsoft.Terminal.Wpf;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;

namespace Agmen.Hosting;

public enum TabState { Pending, Starting, Running, Ended, Failed }

/// <summary>
/// One agent session living in an Agmen tab: a terminal control running the agent's CLI
/// (Claude Code, Codex or Antigravity) on a pseudo-console, plus everything the
/// sidebar card shows about it.
/// </summary>
public sealed class HostedTab : INotifyPropertyChanged
{
    /// <summary>Windows Terminal's default Campbell scheme, as COLORREF values (0x00BBGGRR).</summary>
    private static readonly TerminalTheme Campbell = new()
    {
        DefaultBackground = 0x0C0C0C,
        DefaultForeground = 0xCCCCCC,
        DefaultSelectionBackground = 0x5A5A5A,
        CursorStyle = CursorStyle.BlinkingBar,
        ColorTable = new uint[]
        {
            0x0C0C0C, 0x1F0FC5, 0x0EA113, 0x009CC1, 0xDA3700, 0x981788, 0xDD963A, 0xCCCCCC,
            0x767676, 0x5648E7, 0x0CC616, 0xA5F1F9, 0xFF783B, 0x9E00B4, 0xD6D661, 0xF2F2F2,
        },
    };

    private static readonly string TerminalFont =
        Fonts.SystemFontFamilies.Any(f => f.Source == "Cascadia Mono") ? "Cascadia Mono" : "Consolas";

    private volatile bool _bracketedPaste;
    private string _tail = "";
    // What Codex announces in the terminal. Fed on the read thread; the agent monitor reads it each poll.
    private volatile CodexTerminalState _codexState = new();
    // The agent's question whether to trust the folder, seen on screen before its prompt came up.
    // Set on the read thread; the next poll turns it into an alert, once.
    private volatile bool _trustQuestion;
    private bool _trustQuestionTaken;
    private string _screenTail = "";
    private string? _lastStatus;
    // A session reports "busy" briefly while it starts or resumes. Only a busy spell that
    // begins after the session has been seen at rest is real work worth an alert.
    private bool _seenAtRest;
    private bool _busyIsWork;
    private IntPtr _hwnd;
    private DateTime _startedAt;
    private bool _needsAttention;
    private string? _attentionKind;
    private TabCategory _category;

    public HostedTab(string cwd, string? sessionId, Guid? id = null, string? knownTitle = null,
                     TabCategory category = TabCategory.None, bool isPrimary = false, AgentKind agent = AgentKind.Claude)
    {
        Id = id ?? Guid.NewGuid();
        Cwd = cwd;
        SessionId = sessionId;
        ResumeId = sessionId;
        KnownTitle = knownTitle;
        _category = category;
        IsPrimary = isPrimary;
        Agent = agent;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get; }
    /// <summary>The immutable inherited history available to this tab through read_handoff.</summary>
    public Guid? HandoffId { get; set; }
    internal string? ResumeId { get; private set; }
    internal string? ConfirmedTranscript { get; set; }
    internal bool HasConversationInput { get; private set; }

    internal void BindConfirmedSession(AgentSessionState? state)
    {
        if (state?.StartedAt != StartedAt || state.Agent != Agent || state.SessionId is not { Length: > 0 } id) return;
        if (!RegisterNativeSession(id)) return;
        if (id != SessionId) ConfirmedTranscript = null;
        SessionId = id;
        if (state.Transcript != null) ConfirmedTranscript = state.Transcript;
    }

    /// <summary>
    /// A Claude tab that started a new conversation, such as a fork, knows its session id only
    /// once Claude Code registers it. Read the process's own registry file, so that saving,
    /// closing and History keep the conversation even when the regular session poll fails.
    /// </summary>
    internal bool LearnSessionId()
    {
        if (Agent != AgentKind.Claude || SessionId is not null || !IsRunning) return false;
        if (SessionMonitor.RegisteredSessionId(CurrentPid) is not { } id || !RegisterNativeSession(id)) return false;
        SessionId = id;
        Log.Write($"tab {ShortId}: running session {id}, read from its registry file");
        return true;
    }

    private string? _registeredId;

    private bool RegisterNativeSession(string id)
    {
        if (string.Equals(_registeredId, id, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            WorkspaceSessions.Current.Claim(Agent, id);
            _registeredId = id;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            StateNote = ex.Message;
            return false;
        }
    }
    internal long ActivityVersion { get; private set; }
    public string Cwd { get; }
    /// <summary>The agent CLI this tab runs.</summary>
    public AgentKind Agent { get; }
    /// <summary>The orchestrating session that reads and directs the others.</summary>
    public bool IsPrimary { get; }
    /// <summary>Extra command-line arguments for every start, such as the primary's MCP configuration.</summary>
    public IReadOnlyList<string> ExtraArgs { get; set; } = Array.Empty<string>();
    /// <summary>A first message passed on the command line when this tab starts a brand-new session. Used once.</summary>
    public string? InitialPrompt { get; set; }
    /// <summary>Session name for brand-new sessions (claude --name): its title and its address for other sessions.</summary>
    public string? LaunchName { get; set; }
    /// <summary>A model of this session's own, such as one its parent chose; null uses the agent's setting.</summary>
    public string? LaunchModel { get; set; }
    /// <summary>A reasoning effort of this session's own; null uses the agent's setting.</summary>
    public string? LaunchEffort { get; set; }

    /// <summary>The session whose workflow this one is a step of, and the step; null for any other session.</summary>
    public Guid? FlowHost { get; set; }
    public string? FlowNode { get; set; }
    /// <summary>What the step may use, set each time the session starts.</summary>
    internal Flows.FlowTools? Limits { get; set; }
    /// <summary>The step's settings the session last started with, to notice a change.</summary>
    internal string? LaunchedWith { get; set; }
    /// <summary>The pass this session last got; null until it gets one in this run of Agmen.</summary>
    internal int? FlowPass { get; set; }
    /// <summary>How many of its turns the workflow has dealt with, out of <see cref="TurnsEnded"/>.</summary>
    internal int FlowTurnsSeen { get; set; }
    internal int TurnsEnded { get; private set; }
    /// <summary>Who started the turn under way or just over: "user", or the sender of a typed message.</summary>
    internal string TurnStartedBy => _turnStartedBy;
    /// <summary>The user looks at this session's inspector, or its workflow, rather than its terminal.</summary>
    internal bool ShowsSide { get; set; }
    /// <summary>The page shown in the terminal's place is the session's workflow, not its inspector.</summary>
    internal bool SideIsFlow { get; set; }
    /// <summary>With the inspector or the workflow, the terminal shows too, beside or below it.</summary>
    internal bool ShowsBoth { get; set; }
    internal bool ShowsTerminal => !ShowsSide || ShowsBoth;

    /// <summary>How the agent starts: the user's settings for it, with this session's own model and effort.</summary>
    private AgentLaunch Launch
    {
        get
        {
            var settings = AgentSettings.For(Agent);
            return settings with { Model = LaunchModel ?? settings.Model, Effort = LaunchEffort ?? settings.Effort };
        }
    }
    /// <summary>
    /// For agents other than Claude: whether Agmen can be sure the agent's own prompt, not a
    /// trust question, would take typed text. Set from the agent monitor after every poll.
    /// </summary>
    public bool AgentReady { get; set; }
    /// <summary>The conversation this tab resumes; once the agent reports it, the one it is actually running.</summary>
    public string? SessionId { get; private set; }
    /// <summary>Last name seen for the session, shown before it registers and saved with the workspace.</summary>
    public string? KnownTitle { get; private set; }
    public TabState State { get; private set; } = TabState.Pending;
    public string? StateNote { get; private set; }
    public int Pid { get; private set; }
    public EasyTerminalControl? Terminal { get; private set; }
    /// <summary>Registry and transcript data for the running process, matched by pid.</summary>
    public SessionViewModel? Session { get; private set; }

    // ------------------------------------------------------------ lifecycle

    /// <summary>
    /// Create a fresh terminal running the tab's agent, resuming <see cref="SessionId"/> when
    /// known. The process starts once the control is loaded into the window. Returns null
    /// when the agent is not installed.
    /// </summary>
    public EasyTerminalControl? Start()
    {
        Stop();
        LoginEnvironment.Apply();   // the child inherits our environment, so refresh it from the registry
        if (SessionId is null && HandoffId.HasValue && !HasQueuedKey("handoff")) InitialPrompt ??= WorkspaceWindow.HandoffPrompt(HandoffId);
        bool withPrompt;
        var commandLine = Agent == AgentKind.Claude ? ClaudeCommand(out withPrompt) : OtherAgentCommand(out withPrompt);
        if (commandLine is null) return null;
        if (SessionId is { Length: > 0 } id && !RegisterNativeSession(id))
        {
            MarkEnded(StateNote);
            return null;
        }
        return StartTerminal(commandLine, withPrompt);
    }

    internal EasyTerminalControl StartTerminal(string commandLine, bool withPrompt = false)
    {
        ResumeId = SessionId;
        HasConversationInput = withPrompt;
        ConfirmedTranscript = null;
        ActivityVersion++;

        TerminalProviders.Watch();
        var ctl = new EasyTerminalControl
        {
            StartupCommandLine = commandLine,
            Win32InputMode = true,
            InputCapture = EasyTerminalControl.INPUT_CAPTURE.TabKey | EasyTerminalControl.INPUT_CAPTURE.DirectionKeys,
            FontFamilyWhenSettingTheme = new FontFamily(TerminalFont),
            FontSizeWhenSettingTheme = 12,
        };
        ctl.SetValue(EasyTerminalControl.WorkingDirectoryProperty, Cwd);
        ctl.Theme = Campbell;
        // What a terminal still writes as it closes says nothing about the one after it.
        ctl.ConPTYTerm.InterceptOutputToUITerminal = (ref Span<char> output) => { if (Terminal == ctl) WatchOutput(ref output); };
        // Dictation, the emoji panel and a right-click paste put text in the prompt without a key press.
        ctl.ConPTYTerm.InterceptInputToTermApp = (ref Span<char> sent) =>
        {
            if (Terminal != ctl || !PromptInput.HoldsText(sent)) return;
            if (ctl.Dispatcher.CheckAccess()) NoteUserKey(clearsInput: false);
            else ctl.Dispatcher.InvokeAsync(() => { if (Terminal == ctl) NoteUserKey(clearsInput: false); });
        };
        // The library starts two output readers and keeps whichever runs first. When its start
        // thread wins, that thread never gets to close the console host, so every ended session
        // left an OpenConsole.exe behind. Hold the start thread until the terminal's reader runs,
        // which it never does when the tab has closed in the meantime.
        var term = ctl.ConPTYTerm;
        term.TermReady += (_, _) => SpinWait.SpinUntil(() => term.ReadLoopStarted || Terminal != ctl, TimeSpan.FromSeconds(5));

        if (!string.IsNullOrEmpty(Session?.Name)) KnownTitle = Session.Name;
        Terminal = ctl;
        Session = null;
        Pid = 0;
        AgentReady = false;
        _hwnd = IntPtr.Zero;
        _bracketedPaste = false;
        _tail = "";
        _codexState = new CodexTerminalState();
        _trustQuestion = false;
        _trustQuestionTaken = false;
        _screenTail = "";
        _lastStatus = null;
        _seenAtRest = false;
        _statusSince = null;
        _busyIsWork = false;
        _startedAt = DateTime.Now;
        _userDraft = false;
        _restSince = DateTime.MaxValue;
        _deliveredAt = null;
        _inFlight = null;
        _inFlightStarted = false;
        if (_promptOnCommandLine is not null && ReportFirstPromptTo is { } reportTo)
        {
            // The first message went in on the command line: follow its turn as if it had been typed.
            _inFlight = new OutboxMessage { Text = _promptOnCommandLine, Origin = "parent", ReportTo = reportTo };
            _deliveredAt = DateTime.Now;
            _deliveredOrigin = "parent";
        }
        _turnStartedBy = "user";
        // Kept in case agy refuses the agent and the session has to start again with its first message.
        _firstPrompt = _promptOnCommandLine;
        _firstPromptReportTo = ReportFirstPromptTo;
        _lastDelivered = null;
        _promptOnCommandLine = null;
        ReportFirstPromptTo = null;
        ToolServerSeen = false;
        _restarting = false;
        State = TabState.Starting;
        StateNote = null;
        Raise(string.Empty);
        Log.Write($"tab {ShortId}: start {AgentCommand.ForLog(commandLine, withPrompt)} in {Cwd}");
        return ctl;
    }

    /// <summary>claude.exe with the tab's extra arguments, resuming or starting fresh. Null when Claude Code isn't installed.</summary>
    private string? ClaudeCommand(out bool withPrompt)
    {
        withPrompt = false;
        if (AgentCommand.Find(AgentKind.Claude) is not { } claude)
        {
            Fail("Claude Code isn't installed, or isn't on PATH");
            return null;
        }

        // A session that never got a message has nothing to resume, and claude --resume would
        // exit at once. Start a fresh session in the same folder instead.
        if (SessionId is not null && !RestoreService.HasTranscript(SessionId))
        {
            Log.Write($"tab {ShortId}: {SessionId} has no saved conversation yet, starting a new session instead");
            SessionId = null;
            if (HandoffId.HasValue) InitialPrompt ??= WorkspaceWindow.HandoffPrompt(HandoffId);
        }

        var cmd = new System.Text.StringBuilder(Quote(claude.Program));
        if (claude.Script is not null) cmd.Append(' ').Append(QuoteArg(claude.Script));
        foreach (var arg in AgentSettings.ClaudeArgs(Launch).Concat(ExtraArgs)) cmd.Append(' ').Append(QuoteArg(arg));
        if (SessionId is null && !string.IsNullOrWhiteSpace(LaunchName)) cmd.Append(" --name ").Append(QuoteArg(LaunchName));
        if (SessionId is not null) cmd.Append(" --resume ").Append(SessionId);
        else if (!string.IsNullOrWhiteSpace(InitialPrompt)) cmd.Append(" -- ").Append(QuoteArg(InitialPrompt));   // it may start with a dash
        // A prompt on the command line waits for Claude to be ready, including any folder trust question.
        withPrompt = SessionId is null && !string.IsNullOrWhiteSpace(InitialPrompt);
        InitialPrompt = null;
        return cmd.ToString();
    }

    /// <summary>
    /// The command line for Codex or Antigravity, resuming <see cref="SessionId"/> when known.
    /// Codex gets Agmen's tool server and turn-finished notify command as -c overrides;
    /// Antigravity reads its own from the global config that Connect writes, and starts as the
    /// agmen agent that Connect installs.
    /// Null when the agent isn't installed.
    /// </summary>
    private string? OtherAgentCommand(out bool withPrompt)
    {
        withPrompt = false;
        _startedWithAgent = false;
        var prompt = SessionId is null && !string.IsNullOrWhiteSpace(InitialPrompt) ? InitialPrompt : null;
        InitialPrompt = null;
        var cmd = new System.Text.StringBuilder();
        switch (Agent)
        {
            case AgentKind.Codex:
                if (AgentCommand.Find(AgentKind.Codex) is not { } codex)
                {
                    Fail("Codex isn't installed, or isn't on PATH");
                    return null;
                }
                cmd.Append(Quote(codex.Program));
                if (codex.Script is not null) cmd.Append(' ').Append(QuoteArg(codex.Script));
                // Newer versions attach to a shared daemon, which would put their MCP processes outside the tab.
                if (codex.Has("--no-daemon")) cmd.Append(" --no-daemon");
                if (SessionId is not null) cmd.Append(" resume");
                // Like a Claude Code primary, a Codex one gets Agmen's tools and not the user's other
                // MCP servers: it directs sessions and does no work of its own.
                var servers = IsPrimary ? Enumerable.Empty<string>() : Limits is { } some ? Flows.FlowLimits.CodexShared(some) : SharedServers.CodexOverrides();
                foreach (var arg in (Limits is { } limits ? Flows.FlowLimits.Codex(Launch, limits) : AgentSettings.CodexArgs(Launch)).Concat(ToolServer.CodexOverrides(IsPrimary)).Concat(servers))
                    cmd.Append(' ').Append(QuoteArg(arg));
                if (SessionId is not null) cmd.Append(' ').Append(QuoteArg(SessionId));
                else if (prompt is not null)
                {
                    cmd.Append(" -- ").Append(QuoteArg(prompt));
                    withPrompt = true;
                    _promptOnCommandLine = prompt;
                }
                break;
            case AgentKind.Antigravity:
                if (AgentCommand.Find(AgentKind.Antigravity) is not { } agy)
                {
                    Fail("Antigravity isn't installed, or isn't on PATH");
                    return null;
                }
                AgentConnect.KeepServersShared();
                cmd.Append(Quote(agy.Program));
                // The agmen agent, Antigravity's default with Agmen's guide, also on resume, so a
                // conversation started before Connect picks it up.
                // Not after agy refused to run it: see TakeAgentRefusal.
                if (!WithoutAgent && AgentConnect.SessionAgent() is { } agyAgent)
                {
                    cmd.Append(" --agent ").Append(agyAgent);
                    _startedWithAgent = true;
                }
                foreach (var arg in AgentSettings.AntigravityArgs(Launch)) cmd.Append(' ').Append(QuoteArg(arg));
                if (SessionId is not null) cmd.Append(" --conversation ").Append(QuoteArg(SessionId));
                else if (prompt is not null)
                {
                    cmd.Append(" -i ").Append(QuoteArg(prompt));
                    withPrompt = true;
                    _promptOnCommandLine = prompt;
                }
                break;
        }
        return cmd.ToString();
    }

    /// <summary>Kill the session's process, if one is running.</summary>
    public void Stop()
    {
        if (Terminal?.ConPTYTerm is not { } term) return;
        // The control creates the process on another thread. One that isn't there yet must not outlive its tab.
        if (term.Process is null) term.TermReady += (_, _) => Kill();
        Kill();

        void Kill()
        {
            try { term.StopExternalTermOnly(); }
            catch (Exception ex) { Log.Write($"tab {ShortId}: stop failed: {ex.Message}"); }
            _consoleClosed = CloseConsoleAsync(term);
        }
    }

    private Task _consoleClosed = Task.CompletedTask;

    /// <summary>
    /// Stop the process and take its terminal off the window for good. Programs that read the
    /// terminal, such as a screen reader, are cut off at once. The terminal itself goes when its
    /// console has closed and nothing writes to it any more.
    /// </summary>
    internal void ReleaseTerminal()
    {
        if (Terminal is not { } ctl) return;
        Stop();
        var term = ctl.ConPTYTerm;
        var closed = _consoleClosed;
        var host = FindHwndHost(ctl);
        Terminal = null;
        _hwnd = IntPtr.Zero;
        (ctl.Parent as System.Windows.Controls.Panel)?.Children.Remove(ctl);
        ctl.Terminal.Connection = null;   // its console's last output goes nowhere
        if (host is null || host.Handle == IntPtr.Zero) return;   // it never got a window
        TerminalProviders.Disconnect(host.Handle);
        _ = DestroyAsync();

        async Task DestroyAsync()
        {
            try
            {
                await closed;
                // The thread that reads the console closes this stream as it ends.
                for (int i = 0; i < 100 && term.ConsoleOutStream is { CanRead: true }; i++) await Task.Delay(50);
                if (term.ConsoleOutStream is { CanRead: true }) Log.Write($"tab {ShortId}: its console is still being read, so its terminal stays in memory");
                else TerminalProviders.Destroy(host);
            }
            catch (Exception ex) { Log.Write($"tab {ShortId}: couldn't destroy its terminal: {ex.Message}"); }
        }
    }

    /// <summary>
    /// Close the pseudo-console once its process has gone, which ends its OpenConsole.exe host.
    /// The library does this itself only when its start thread wasn't left reading (see <see cref="Start"/>).
    /// </summary>
    private async Task CloseConsoleAsync(TermPTY term)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until && StillRunning()) await Task.Delay(100);
        // Closing waits for the host to flush its output and exit, so keep it off the UI thread.
        await Task.Run(() =>
        {
            try { ((ITerminalConnection)term).Close(); }
            catch (Exception ex) { Log.Write($"tab {ShortId}: closing the console failed: {ex.Message}"); }
        });

        bool StillRunning()
        {
            try { return term.Process is { HasExited: false }; }
            catch (Exception) { return false; }   // already gone
        }
    }

    // Set while a restart waits for the old process to exit, so the tab doesn't count as ended.
    private bool _restarting;

    /// <summary>
    /// Kill the session's process for a restart and wait, up to a limit, until it has exited, so
    /// its conversation is never open in two processes at once.
    /// </summary>
    public async Task<bool> StopForRestartAsync(TimeSpan limit)
    {
        if (_restarting) return false;
        var process = Terminal?.ConPTYTerm?.Process;
        if (process is null && State == TabState.Starting) return false;
        _restarting = true;
        Stop();
        if (process is null) return true;
        var until = DateTime.UtcNow + limit;
        do
        {
            try
            {
                if (process.HasExited) return true;
            }
            catch (InvalidOperationException) { break; }
            await Task.Delay(100);
        } while (DateTime.UtcNow < until);
        _restarting = false;
        Log.Write($"tab {ShortId}: couldn't confirm that its process stopped");
        return false;
    }

    internal string? SwapBlockReason()
    {
        if (_restarting || State is TabState.Starting or TabState.Pending) return "The session is starting or restarting.";
        if (IsBusy || IsWaiting) return "Wait for the current turn or answer the pending prompt first.";
        if (_userDraft) return "Send or clear your draft first.";
        if (HasQueued || _turnReport is not null || _inFlightStarted
            || _deliveredAt is { } at && DateTime.Now - at < TimeSpan.FromSeconds(20))
            return "Finish or discard the pending messages first.";
        return null;
    }

    /// <summary>Show the tab as ended without starting it, e.g. restored after the user exited Claude.</summary>
    public void MarkEnded(string? note)
    {
        State = TabState.Ended;
        StateNote = note;
        Raise(string.Empty);
    }

    /// <summary>Refresh process state. Returns true when the session has just ended.</summary>
    public bool Poll()
    {
        if (Terminal is null || _restarting || State is TabState.Pending or TabState.Ended or TabState.Failed) return false;
        try
        {
            if (Terminal.ConPTYTerm?.Process is ProcessFactory.WrappedProcess wp)
            {
                if (Pid == 0)
                {
                    Pid = wp.Pid;
                    State = TabState.Running;
                    Raise(string.Empty);
                    Log.Write($"tab {ShortId}: running as pid {Pid}");
                }
                bool exited;
                try { exited = wp.HasExited; }
                catch (Exception) { exited = true; }   // already gone before we first looked
                if (!exited) return false;

                int? code = null;
                try { code = wp.Process.ExitCode; } catch (Exception) { /* exit code unavailable */ }
                ReportOpenMessage();
                _inFlight = null;
                _inFlightStarted = false;
                _deliveredAt = null;
                State = TabState.Ended;
                StateNote = code is null or 0 ? "session ended" : $"session ended (exit code {code})";
                Raise(string.Empty);
                Log.Write($"tab {ShortId}: {StateNote}");
                return true;
            }
            if ((DateTime.Now - _startedAt).TotalSeconds > 45)
                Fail($"{AgentProfiles.DisplayName(Agent)} did not start");
        }
        catch (Exception ex) { Log.Write($"tab {ShortId}: poll failed: {ex.Message}"); }
        return false;
    }

    /// <summary>The files the session sent to the user, oldest first. They stay when the session ends.</summary>
    internal IReadOnlyList<Services.SentFile> SentFiles { get; private set; } = [];
    /// <summary>The user hid the files sent up to this time.</summary>
    internal DateTimeOffset? FilesHiddenUpTo { get; set; }
    /// <summary>Whether the files are hidden: a file sent since then shows them again.</summary>
    internal bool FilesHidden => FilesHiddenUpTo is { } upTo && SentFiles.All(f => f.SentAt is not { } at || at <= upTo);

    internal void HideFiles(bool hide) =>
        FilesHiddenUpTo = hide ? SentFiles.Max(f => f.SentAt) ?? DateTimeOffset.Now : null;

    /// <summary>
    /// Apply the latest registry data for this tab's process. Returns "finished" or "waiting" when
    /// the agent has just handed the turn back to the user, and "trust" when it asks about the folder.
    /// </summary>
    public string? UpdateFrom(SessionInfo info)
    {
        if (info.SessionId.Length > 0 && !RegisterNativeSession(info.SessionId)) return null;
        if (Session is null) Session = new SessionViewModel(info);
        else Session.Update(info);
        if (!string.IsNullOrEmpty(info.SessionId)) SessionId = info.SessionId;
        if (!string.IsNullOrEmpty(info.Name)) KnownTitle = info.Name;
        SentFiles = info.SentFiles;

        // When the session last did anything, to tell whether a message typed in was taken. Claude
        // Code's registry changes only when its status does; the other agents report it.
        var activity = info.LastActivity?.LocalDateTime;
        if (Agent == AgentKind.Claude && info.UpdatedAt != default && info.UpdatedAt.LocalDateTime > (activity ?? DateTime.MinValue))
            activity = info.UpdatedAt.LocalDateTime;
        if (activity is not null) _activityAt = activity;

        var status = info.EffectiveStatus;
        // A turn can start and end between two polls: the session rests as it did before, but since a
        // later time, after Agmen typed a message in. The end of a background command does that too, and
        // the first time an agent says since when it rests, as it starts, tells nothing.
        var (restedSince, since) = (_statusSince, info.StatusSince?.LocalDateTime);
        _statusSince = since;
        if (_deliveredAt is { } typed && AtRest(_lastStatus) && AtRest(status) && since > typed && restedSince is not null && since != restedSince
            && !(_lastStatus == "shell" && status == "idle")) Follow("busy", since: typed);
        return Follow(status, since: since ?? DateTime.Now);
    }

    /// <summary>Take the session's status one step further. Returns what to alert the user to, if anything.</summary>
    private string? Follow(string status, DateTime since)
    {
        if (status != _lastStatus) ActivityVersion++;
        string? alert = null;
        if (status == "busy" && _lastStatus != "busy")
        {
            _busyIsWork = _seenAtRest;
            // A turn began, so whatever the user had typed before it has been sent.
            _userDraft = _userDraft && _lastKeyAt > since;
            _typedNotSent = false;
            // Started by a message Agmen typed in, or else by the user, unless it goes on after a question.
            if (_deliveredAt is null)
            {
                if (_lastStatus != "waiting") _turnStartedBy = "user";
            }
            else
            {
                _turnStartedBy = _deliveredOrigin ?? "user";
                if (_turnStartedBy == "parent") _workFromParent = true;
                _deliveredAt = null;
                _inFlightStarted = _inFlight is not null;
            }
            _lastDelivered = null;   // it started its turn
        }
        if (_lastStatus == "busy" && status != "busy" && _busyIsWork) alert = status == "waiting" ? "waiting" : "finished";
        // The first thing Agmen sees of a session may be a question it starts with.
        else if (status == "waiting" && _lastStatus != "waiting") alert = "waiting";
        // A turn can also end while it waits on the user: they cancel it, or dismiss its question.
        else if (_lastStatus == "waiting" && AtRest(status) && _busyIsWork) alert = "finished";
        // Work its parent gave it is the parent's to follow up, not the user's.
        if (alert == "finished" && WorksForParent) alert = null;
        if (_lastStatus is "busy" or "waiting" && AtRest(status)) TurnsEnded++;
        if (_lastStatus is "busy" or "waiting" && AtRest(status) && _inFlight is not null && _inFlightStarted)
        {
            _turnReport = (_inFlight, "idle");
            _inFlight = null;
            _inFlightStarted = false;
        }
        if (AtRest(status)) { if (!AtRest(_lastStatus)) _restSince = DateTime.Now; }
        else _restSince = DateTime.MaxValue;
        if (status != "busy") _seenAtRest = true;
        _lastStatus = status;
        Raise(string.Empty);
        return alert == "waiting" && AsksTrust ? "trust" : alert;
    }

    public void Flag(string kind)
    {
        _attentionKind = kind;
        _needsAttention = true;
        Raise(nameof(NeedsAttention));
        Raise(nameof(AttentionText));
    }

    private void Fail(string message)
    {
        ReportOpenMessage();
        State = TabState.Failed;
        StateNote = message;
        Raise(string.Empty);
        Log.Write($"tab {ShortId}: failed: {message}");
    }

    // ------------------------------------------------------ clipboard

    /// <summary>
    /// Track whether Claude turned on bracketed paste (DECSET 2004), the way a terminal
    /// does, so pasted text can be wrapped and its line breaks do not send the message, and
    /// notice the agent asking whether to trust the folder. Runs on the pseudo-console read thread.
    /// </summary>
    internal void WatchOutput(ref Span<char> str)
    {
        var s = _tail + str.ToString();
        int on = s.LastIndexOf("\x1b[?2004h", StringComparison.Ordinal);
        int off = s.LastIndexOf("\x1b[?2004l", StringComparison.Ordinal);
        if (on >= 0 || off >= 0) _bracketedPaste = on > off;
        _tail = s.Length > 16 ? s[^16..] : s;

        if (Agent == AgentKind.Codex) _codexState.Read(str.ToString());

        // The question comes before the agent's prompt, and only then. Codex announces its own.
        if (!_trustQuestion && (Agent == AgentKind.Claude && Session is null || Agent == AgentKind.Antigravity && !AgentReady))
        {
            var text = _screenTail + Visible(str.ToString());
            if (TrustQuestion.IsMatch(text)) _trustQuestion = true;
            _screenTail = text.Length > 80 ? text[^80..] : text;
        }
    }

    private bool _startedWithAgent;
    private string? _firstPrompt;
    private Guid? _firstPromptReportTo;
    private OutboxMessage? _lastDelivered;

    /// <summary>
    /// Start Antigravity as its default agent, not the agmen agent. Set for as long as this tab
    /// stays open, once agy has refused to run the agmen agent in it.
    /// </summary>
    public bool WithoutAgent { get; private set; }

    /// <summary>
    /// True once, when this tab should start again as agy's default agent because agy refuses to
    /// run the agmen agent. agy does that when the agent names a tool this version of agy doesn't
    /// have: the session stays open and answers every message with that error. The default agent
    /// has the same tools, and Agmen's. The message that got the error goes back to be passed
    /// again: the first message from the command line, or the one Agmen typed in. Only a new
    /// session can do this. A resumed conversation keeps its agent whatever the command line says.
    /// </summary>
    public bool TakeAgentRefusal()
    {
        if (Agent != AgentKind.Antigravity || !_startedWithAgent || WithoutAgent || State != TabState.Running || SessionId is not null)
            return false;
        WithoutAgent = true;
        if (_firstPrompt is not null)
        {
            InitialPrompt = _firstPrompt;
            ReportFirstPromptTo = _firstPromptReportTo;
        }
        if (_lastDelivered is { } typed)
        {
            _outbox.Insert(0, typed);
            RaiseQueue();
        }
        _turnReport = null;   // no turn ended: the message starts one in the new session
        return true;
    }

    private static readonly Regex TrustQuestion = new(@"trust\s+(?:this\s+folder|the\s+contents\s+of\s+this)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CursorForward = new(@"\x1b\[\d*C", RegexOptions.Compiled);
    private static readonly Regex Escape = new(@"\x1b(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)|[@-Z\\-_])", RegexOptions.Compiled);

    /// <summary>Terminal output as the text it shows: the pseudo-console writes some spaces as cursor moves.</summary>
    private static string Visible(string output) => Escape.Replace(CursorForward.Replace(output, " "), "");

    /// <summary>True once, when the agent has just asked whether to trust the folder.</summary>
    public bool TakeTrustQuestion()
    {
        if (!_trustQuestion || _trustQuestionTaken) return false;
        _trustQuestionTaken = true;
        return AsksTrust;
    }

    /// <summary>
    /// The agent's question whether to trust the folder is on the screen. Codex says so itself. Claude
    /// registers its session once it is answered. In a folder Antigravity trusts it is no question,
    /// but an earlier conversation that talks of one.
    /// </summary>
    private bool AsksTrust => Agent == AgentKind.Codex ? _codexState.AsksTrust
        : _trustQuestionTaken && (Agent == AgentKind.Claude ? Session is null : !AgentReady);

    /// <summary>Paste text the way Windows Terminal does. The control itself would send Ctrl+V as a keystroke.</summary>
    /// <returns>False when the session can't take it yet, so the key goes on to the terminal as it is.</returns>
    public bool Paste(string text)
    {
        if (State is not (TabState.Running or TabState.Starting) || Terminal?.ConPTYTerm is not { } term) return false;
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        term.WriteToTerm(_bracketedPaste ? "\x1b[200~" + text + "\x1b[201~" : text);
        return true;
    }

    /// <summary>Text selected with the terminal's own selection (Shift+drag), if any.</summary>
    public string? SelectedText
    {
        get
        {
            try { return Terminal?.Terminal?.GetSelectedText(); }
            catch (Exception) { return null; }
        }
    }

    /// <summary>True when the window handle belongs to this tab's terminal, i.e. it has keyboard focus.</summary>
    public bool OwnsWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var own = TerminalWindow;
        return own != IntPtr.Zero && (hwnd == own || IsChild(own, hwnd));
    }

    /// <summary>The terminal's own window, which serves its text to UI Automation; zero before it exists.</summary>
    internal IntPtr TerminalWindow
    {
        get
        {
            if (Terminal is null) return IntPtr.Zero;
            if (_hwnd == IntPtr.Zero) _hwnd = FindHwndHost(Terminal)?.Handle ?? IntPtr.Zero;
            return _hwnd;
        }
    }

    /// <summary>How many columns the terminal shows, so a row filled to the last one reads as wrapped.</summary>
    internal int TerminalColumns
    {
        get
        {
            try { return Terminal?.Terminal?.Columns ?? 0; }
            catch (Exception) { return 0; }
        }
    }

    // ------------------------------------------------------ messages typed in for the primary

    private readonly List<OutboxMessage> _outbox = new();
    // The user pressed keys in this tab since the last turn began: there may be a half-typed
    // message in Claude's prompt, and typing into it would mangle both.
    private bool _userDraft;
    private DateTime _restSince = DateTime.MaxValue;
    private DateTime? _statusSince;
    private DateTime? _deliveredAt;
    // Who typed in the message that went in last ("parent", "child" or "agmen"), and who started
    // the turn under way or just over: that sender, or "user".
    private string? _deliveredOrigin;
    private string _turnStartedBy = "user";
    // Its parent gave the session the work it is on, not the user. A child's report, an answer to its
    // question or a command that ends starts a turn too, but only carries that work on, and so does a restart.
    private bool _workFromParent;
    private OutboxMessage? _inFlight;
    private bool _inFlightStarted;
    private (OutboxMessage Message, string Outcome)? _turnReport;
    private bool _trusted;
    private DateTime _trustCheckedAt = DateTime.MinValue;

    public int QueuedCount => _outbox.Count;
    public bool HasQueued => _outbox.Count > 0;
    public bool HasQueuedKey(string key) => _outbox.Any(m => m.Key == key);

    /// <summary>Queue a message for this session's prompt. A keyed message replaces an older one with the same key.</summary>
    public void Enqueue(OutboxMessage message)
    {
        ActivityVersion++;
        if (message.Key is not null) _outbox.RemoveAll(m => m.Key == message.Key);
        _outbox.Add(message);
        RaiseQueue();
    }

    /// <summary>A message waits to go in, or went in and hasn't started its turn yet.</summary>
    internal bool MessageUnderWay => _outbox.Count > 0 || _deliveredAt is not null;

    /// <summary>The session has been at its prompt for at least this long.</summary>
    internal bool AtRestFor(TimeSpan time) => IsRunning && AtRest(_lastStatus) && DateTime.Now - _restSince >= time;

    /// <summary>Take back queued messages that no longer apply.</summary>
    internal void DropMessages(Predicate<OutboxMessage> which)
    {
        if (_outbox.RemoveAll(which) > 0) RaiseQueue();
    }

    /// <summary>Press Esc, which stops the turn under way in every agent.</summary>
    internal void Interrupt()
    {
        if (State != TabState.Running || Terminal?.ConPTYTerm is not { } term) return;
        term.WriteToTerm("\x1b");
        Log.Write($"tab {ShortId}: interrupted by its workflow");
    }

    public int ClearQueue()
    {
        int n = _outbox.Count;
        if (n > 0) ActivityVersion++;
        _outbox.Clear();
        RaiseQueue();
        return n;
    }

    /// <summary>Why queued messages have not gone out yet, in words for the card and the primary.</summary>
    public string HoldReason
    {
        get
        {
            if (State is TabState.Pending or TabState.Starting || StillStarting) return "the session is still starting";
            if (State != TabState.Running) return "the session isn't running";
            if (_lastStatus is null) return IsTrustedFolder() ? "the session hasn't reached its prompt yet" : NotReadyReason;
            if (_lastStatus == "busy") return "the session is working, and gets it when it finishes this turn";
            if (_lastStatus == "waiting") return "the session is waiting for the user to answer it";
            if (_userDraft) return Agent == AgentKind.Claude
                ? "the user has typed in that tab without sending, so it goes in as soon as the prompt there is empty"
                : "the user has typed in that tab without sending, so it waits until they send or clear it";
            if (!IsTrustedFolder()) return NotReadyReason;
            if (_deliveredAt is not null) return "the previous message is still being taken in";
            return "it goes out within a few seconds";
        }
    }

    /// <summary>
    /// Type the next queued message into Claude's prompt and send it, if that is safe now: the
    /// session is idle and has been for the message's settle time, it isn't waiting on the
    /// user, the user has nothing half-typed here, and the folder has been trusted. With
    /// <paramref name="force"/> (the user's own "deliver now") a possible draft is ignored.
    /// </summary>
    public bool TryDeliver(bool force = false)
    {
        if (_outbox.RemoveAll(m => m.CanDeliver?.Invoke() == false) is > 0 and var dropped)
        {
            Log.Write($"tab {ShortId}: dropped {dropped} queued message(s): the sessions they were between have moved or closed");
            RaiseQueue();
        }
        if (_outbox.Count == 0 || State != TabState.Running || Terminal is not { } ctl) return false;
        var now = DateTime.Now;
        if (_deliveredAt is { } at)
        {
            if (now - at < TimeSpan.FromSeconds(20)) return false;   // the last one has not started a turn yet
            Log.Write($"tab {ShortId}: a delivered message started no turn");
            _deliveredAt = null;
            _inFlight = null;
        }
        if (!AtRest(_lastStatus) || !_seenAtRest || StillStarting) return false;
        if (_userDraft && !force) return false;
        var next = _outbox[0];
        if (!force && now - _restSince < next.MinIdle) return false;
        if (!IsTrustedFolder()) return false;

        _outbox.RemoveAt(0);
        ActivityVersion++;
        _deliveredAt = now;
        _deliveredOrigin = next.Origin;
        _inFlight = next.ReportBack ? next : null;
        _inFlightStarted = false;
        _lastDelivered = next;
        TypeMessage(ctl, next);
        Log.Write($"tab {ShortId}: delivered a message from {next.Origin} ({next.Text.Length} chars)");
        RaiseQueue();
        return true;
    }

    private DateTime _draftCheckedAt = DateTime.MinValue;
    private long _draftCheckedVersion;
    private DateTime _lastKeyAt = DateTime.MinValue;
    private bool _draftChecking;

    /// <summary>
    /// A key the user pressed here since the last turn began holds queued messages, in case
    /// something is half-typed in the prompt. A key doesn't say whether text is left, so look at
    /// the input box itself once it was pressed, and every few seconds while a message waits on
    /// that alone, and let the message go once the box is empty. Call it on the UI thread, after a poll.
    /// </summary>
    public async void CheckDraft()
    {
        if (!_userDraft || Agent != AgentKind.Claude || _outbox.Count == 0 && _draftCheckedVersion == _userInputVersion   // the only box it can read
            || _draftChecking || State != TabState.Running || !AtRest(_lastStatus) || _deliveredAt is not null) return;
        if (DateTime.UtcNow - _draftCheckedAt < TimeSpan.FromSeconds(4) || DateTime.Now - _lastKeyAt < TimeSpan.FromSeconds(1)) return;
        var terminal = TerminalWindow;
        if (terminal == IntPtr.Zero) return;
        _draftCheckedAt = DateTime.UtcNow;
        _draftChecking = true;
        var inputVersion = _userInputVersion;
        var agent = Agent;
        try
        {
            // The terminal answers UI Automation on the UI thread, so ask from another one.
            var rows = await Task.Run(() => TerminalText.LastRows(terminal, 60));
            if (rows is null) return;
            _draftCheckedVersion = inputVersion;
            if (PromptInput.IsEmpty(agent, rows) != true) return;
            if (inputVersion != _userInputVersion || !_userDraft || !AtRest(_lastStatus)) return;
            _userDraft = false;
            _typedNotSent = false;
            if (HasQueued) Log.Write($"tab {ShortId}: the prompt is empty, so the {_outbox.Count} held message(s) can go in");
            Raise(string.Empty);
            RaiseQueue();
            TryDeliver();
        }
        catch (Exception ex) { Log.Write($"tab {ShortId}: couldn't read the prompt: {ex.Message}"); }
        finally { _draftChecking = false; }
    }

    /// <summary>
    /// Claude is at its prompt: "idle", or "shell" when its turn is over but a background
    /// command it started is still running.
    /// </summary>
    private static bool AtRest(string? status) => status is "idle" or "shell";

    /// <summary>The message whose sender still waits to hear how it went: its turn is under way, or it hasn't gone in yet.</summary>
    internal OutboxMessage? OpenMessage => _inFlight ?? _outbox.FirstOrDefault(m => m.ReportBack);

    /// <summary>The open message that went in, which a restart loses. One that waits goes in after it.</summary>
    internal OutboxMessage? MessageTakenIn => _inFlight;

    /// <summary>The session is over: whoever gave it work hears that no answer comes.</summary>
    private void ReportOpenMessage()
    {
        if (OpenMessage is { } open) _turnReport = (open, _inFlight is null ? "unread" : "ended");
    }

    /// <summary>The message whose turn just finished, and how ("idle", "ended", or "unread" when the session ended before it went in), once.</summary>
    public (OutboxMessage Message, string Outcome)? TakeTurnReport()
    {
        var report = _turnReport;
        _turnReport = null;
        return report;
    }

    /// <summary>
    /// The user pressed a key that reached this terminal, or put text in it another way. Anything but
    /// Enter and the modifiers may leave text in the prompt; Ctrl+C clears it. So does Enter, except after a backslash in
    /// Claude Code, where it adds a line: there <see cref="CheckDraft"/> looks at the prompt itself.
    /// </summary>
    public void NoteUserKey(bool clearsInput, bool submitted = false)
    {
        _userInputVersion++;
        _lastKeyAt = DateTime.Now;
        ActivityVersion++;
        if (submitted && _userDraft)
        {
            HasConversationInput = true;
            if (_lastStatus != "waiting") _workFromParent = false;
        }
        if (submitted || clearsInput) _typedNotSent = false;
        if (submitted && Agent == AgentKind.Claude) return;
        bool before = _userDraft;
        _userDraft = !clearsInput;
        if (before != _userDraft) RaiseQueue();
    }

    /// <summary>
    /// True when typed text would reach the agent's prompt rather than a question it asks first.
    /// For Claude: the folder is trusted. For the others: the agent monitor says so.
    /// </summary>
    private bool IsTrustedFolder()
    {
        if (Agent != AgentKind.Claude) return AgentReady;
        // Claude registers its session only once it is past the trust question; in the home
        // folder, whose trust it never saves, that is the only sign.
        if (_trusted || Session is not null) return true;
        if (DateTime.UtcNow - _trustCheckedAt < TimeSpan.FromSeconds(15)) return false;
        _trustCheckedAt = DateTime.UtcNow;
        _trusted = Orchestration.ClaudeConfig.IsTrusted(Cwd);
        return _trusted;
    }

    /// <summary>
    /// Agents other than Claude report themselves idle before their first turn, while their
    /// screen may still be drawing; give them a few seconds before typing anything in.
    /// </summary>
    private bool StillStarting => Agent != AgentKind.Claude && DateTime.Now - _startedAt < TimeSpan.FromSeconds(6);

    private string NotReadyReason => Agent switch
    {
        AgentKind.Codex when !ToolServerSeen =>
            "Codex hasn't started Agmen's tools yet, so it may be asking the user something first, such as whether to update or to trust the folder",
        AgentKind.Claude when Orchestration.ClaudeConfig.IsHome(Cwd) =>
            "Claude asks the user to trust the home folder every time it starts there, and is waiting for that answer",
        AgentKind.Claude => "Claude is asking the user whether to trust this folder",
        _ => $"{AgentProfiles.DisplayName(Agent)} hasn't finished a turn here and doesn't trust the folder yet, so it may be asking the user to trust it",
    };

    // ------------------------------------------------------ Codex's startup questions

    /// <summary>
    /// The agent has started Agmen's tool server in this run of the tab. Codex starts it only
    /// once it is past its own startup questions, such as whether to update or to trust the
    /// folder, so from then on typed text reaches its prompt and not one of those questions,
    /// where Enter would pick the first answer.
    /// </summary>
    public bool ToolServerSeen { get; private set; }

    public void NoteToolServer() => ToolServerSeen = true;

    /// <summary>
    /// Paste the text, so its line breaks stay inside the message, then press Enter on its
    /// own a moment later, once the agent has taken the paste in.
    /// </summary>
    private async void TypeMessage(EasyTerminalControl ctl, OutboxMessage message)
    {
        try
        {
            var text = PlainMessage(message.Text);
            var term = ctl.ConPTYTerm;
            var inputVersion = _userInputVersion;
            var delivered = _deliveredAt;
            term.WriteToTerm(_bracketedPaste ? "\x1b[200~" + text.Replace('\n', '\r') + "\x1b[201~" : text.Replace('\n', ' '));
            await Task.Delay(EnterDelay(Agent, text.Length));
            if (Terminal != ctl || State != TabState.Running) return;
            if (inputVersion == _userInputVersion && AtRest(_lastStatus) && message.CanDeliver?.Invoke() != false)
            {
                term.WriteToTerm("\r");
                HasConversationInput = true;
                if (Agent == AgentKind.Codex) await PressEnterAgainIfTakenAsNewLine(ctl, inputVersion, delivered);
            }
            else
            {
                // Typed in but not sent: the user typed in the tab meanwhile, the session started
                // working, or the message no longer applies. It waits in the prompt; the card says so.
                var why = inputVersion != _userInputVersion ? "the user typed in the tab"
                    : !AtRest(_lastStatus) ? $"the session is {_lastStatus}" : "the message no longer applies";
                Log.Write($"tab {ShortId}: typed a message but didn't press Enter: {why}");
                _deliveredAt = null;
                _inFlight = null;
                _userDraft = true;
                _typedNotSent = true;
                RaiseQueue();
                Raise(string.Empty);
            }
        }
        catch (Exception ex) { Log.Write($"tab {ShortId}: typing a message failed: {ex.Message}"); }
    }

    private long _userInputVersion;

    /// <summary>
    /// How long after the paste to press Enter. Codex on Windows reads a paste as a burst of
    /// keys, and an Enter that arrives while it is still reading them becomes a new line in the
    /// message instead of sending it. It reads about a character a millisecond on a busy machine,
    /// so a long message waits longer.
    /// </summary>
    internal static TimeSpan EnterDelay(AgentKind agent, int length) => TimeSpan.FromMilliseconds(
        agent == AgentKind.Codex ? Math.Clamp(500 + 2 * length, 500, 8000) : 500);

    /// <summary>
    /// Codex can still take Enter as a new line when it reads the paste more slowly than that.
    /// Its turn then never starts, and the message waits in its prompt until the next one is
    /// typed after it. So while no turn has started since, the session is at rest and nobody has
    /// typed in the tab, press Enter again, twice at most. Enter on an empty prompt does nothing
    /// in Codex, so a turn that started and ended between two polls comes to no harm.
    /// </summary>
    private async Task PressEnterAgainIfTakenAsNewLine(EasyTerminalControl ctl, long inputVersion, DateTime? delivered)
    {
        if (delivered is null) return;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            if (Terminal != ctl || State != TabState.Running || _deliveredAt != delivered
                || inputVersion != _userInputVersion || !AtRest(_lastStatus)) return;
            Log.Write($"tab {ShortId}: Codex took Enter as a new line, so Agmen pressed it again");
            ctl.ConPTYTerm.WriteToTerm("\r");
        }
    }

    internal static string PlainMessage(string text) => new string(text.ReplaceLineEndings("\n").Replace("\t", "    ")
        .Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();

    private void RaiseQueue()
    {
        Raise(nameof(QueuedCount));
        Raise(nameof(HasQueued));
        Raise(nameof(QueueText));
        Raise(nameof(QueueTooltip));
    }

    public string QueueText => $"✉ {_outbox.Count}";

    public string QueueTooltip => _outbox.Count == 0 ? "" :
        $"{_outbox.Count} message{(_outbox.Count == 1 ? "" : "s")} waiting to be typed in: {HoldReason}.\n"
        + "Right-click the tab to deliver now or discard.";

    // ------------------------------------------------------ what the primary says about it

    private string? _note;

    /// <summary>The primary's one-line summary of what this session is doing, shown on its card.</summary>
    public string Note
    {
        get => _note ?? "";
        set
        {
            var note = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_note == note) return;
            _note = note;
            Raise();
            Raise(nameof(HasNote));
            Raise(nameof(Tooltip));
        }
    }

    public bool HasNote => !string.IsNullOrEmpty(_note);

    private string? _toolsMissing;

    /// <summary>
    /// Why this session has none of Agmen's tools and what to do about it, when its agent wasn't
    /// connected to this copy of Agmen as the session started; null when it has them. Its card
    /// says "No Agmen tools" until the session starts again connected.
    /// </summary>
    public string? ToolsMissing
    {
        get => _toolsMissing;
        set
        {
            if (_toolsMissing == value) return;
            _toolsMissing = value;
            Raise(string.Empty);
        }
    }

    public bool HasToolsMissing => _toolsMissing is not null;

    public string ToolsMissingTooltip => _toolsMissing ?? "";

    // ------------------------------------------------------ what the card shows

    public string FolderLeaf
    {
        get
        {
            var leaf = Path.GetFileName(Cwd.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(leaf) ? Cwd : leaf;
        }
    }

    public string Title => IsPrimary ? "Primary"
        : !string.IsNullOrEmpty(Session?.Name) ? Session!.Name
        : !string.IsNullOrEmpty(KnownTitle) ? KnownTitle : FolderLeaf;

    /// <summary>The agent's short name on the card, in its own color.</summary>
    private string? _role;
    private string _roleLine = "";

    /// <summary>The plugin role this session plays in the workspace's workflow, if any.</summary>
    public string? PluginRole
    {
        get => _role;
        set { _role = value; Raise(); }
    }

    /// <summary>The card's role line: the role's icon and name, and the skills it brings.</summary>
    public string RoleLine
    {
        get => _roleLine;
        set
        {
            if (_roleLine == value) return;
            _roleLine = value;
            Raise();
            Raise(nameof(HasRoleLine));
        }
    }

    public bool HasRoleLine => _roleLine.Length > 0;

    public string AgentLabel => AgentProfiles.ShortName(Agent);
    public Brush AgentBrush => AgentProfiles.BadgeBrush(Agent);
    public Visibility AgentBadgeVisibility => Visibility.Visible;

    public DateTime StartedAt => _startedAt;

    /// <summary>The process the tab started, also in the seconds before the poll first records it in <see cref="Pid"/>.</summary>
    public int CurrentPid
    {
        get
        {
            if (State is not (TabState.Running or TabState.Starting) || _restarting) return 0;
            try { return Terminal?.ConPTYTerm?.Process is ProcessFactory.WrappedProcess { HasExited: false } wp ? wp.Pid : 0; }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>This tab as the agent monitor sees it.</summary>
    public AgentTabRef AgentRef() => new(Id, Agent, Cwd, CurrentPid, _startedAt, ResumeId, _codexState.Status);

    // ------------------------------------------------------------ place in the tree

    private Guid? _parentId;
    private int _depth, _childCount;
    private bool _collapsed, _hiddenByCollapse;
    private string? _parentTitle;
    /// <summary>Changes every time this tab moves, including when it moves back under an earlier parent.</summary>
    internal long ParentVersion { get; private set; }

    /// <summary>The session that started this one, or that the user put it under; null at the top level.</summary>
    public Guid? ParentId
    {
        get => _parentId;
        set
        {
            if (_parentId == value) return;
            _parentId = value;
            ParentVersion++;
            Raise();
        }
    }

    /// <summary>Set by the workspace after every change to the tree.</summary>
    public void SetTreePlace(int depth, int childCount, bool hiddenByCollapse, string? parentTitle)
    {
        if (_depth == depth && _childCount == childCount && _hiddenByCollapse == hiddenByCollapse && _parentTitle == parentTitle) return;
        _depth = depth;
        _childCount = childCount;
        _hiddenByCollapse = hiddenByCollapse;
        _parentTitle = parentTitle;
        Raise(string.Empty);
    }

    public int Depth => _depth;
    public int ChildCount => _childCount;
    public bool HasChildren => _childCount > 0;
    public string? ParentTitle => _parentTitle;
    /// <summary>A collapsed parent above this card folds it out of the list.</summary>
    public bool HiddenByCollapse => _hiddenByCollapse;

    /// <summary>The user folded this session's children away under its card.</summary>
    public bool IsCollapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value) return;
            _collapsed = value;
            Raise();
            Raise(nameof(ChildToggleText));
        }
    }

    /// <summary>Indents a child's card under its parent's.</summary>
    public Thickness TreeMargin => new(_depth * 16, 0, 0, 6);
    public Visibility ChildMarkVisibility => _depth > 0 ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Antigravity doesn't say how much its model's context holds, so there is nothing to draw the bar against.</summary>
    public Visibility ContextBarVisibility => Agent == AgentKind.Antigravity ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ChildToggleVisibility => _childCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ChildToggleText => (_collapsed ? "▸ " : "▾ ") + _childCount;

    /// <summary>
    /// The session has messaged its parent since the parent's latest message reached it, so
    /// the parent needs no separate note that the turn is over.
    /// </summary>
    public bool RepliedToParent { get; set; }

    /// <summary>
    /// Who to tell when the turn started by a first message passed on the command line is
    /// over. Codex and Antigravity take a first message that way; it is tracked as if typed.
    /// </summary>
    public Guid? ReportFirstPromptTo { get; set; }
    private string? _promptOnCommandLine;

    /// <summary>Middle-truncated, because same-folder sessions differ only in their last characters.</summary>
    public string DisplayTitle
    {
        get
        {
            if (IsPrimary) return "★ Primary";
            var t = Title;
            return t.Length <= 30 ? t : $"{t[..22]}…{t[^6..]}";
        }
    }

    public bool IsRunning => State == TabState.Running;
    public bool IsBusy => IsRunning && Session?.IsBusy == true;
    public bool IsWaiting => IsRunning && (Session?.StatusText == "waiting" || AsksTrust);
    public bool IsEnded => State is TabState.Ended or TabState.Failed;

    // ------------------------------------------------------ work still going on for the session

    private int _belowWorking, _belowStarting, _belowWaiting;

    /// <summary>Sessions under this one, as the workspace counts them each poll.</summary>
    public void SetBelow(int working, int starting, int waiting)
    {
        if (working == _belowWorking && starting == _belowStarting && waiting == _belowWaiting) return;
        _belowWorking = working;
        _belowStarting = starting;
        _belowWaiting = waiting;
        Raise(string.Empty);
    }

    public int BelowWorking => _belowWorking;
    public int BelowStarting => _belowStarting;
    public int BelowWaiting => _belowWaiting;

    /// <summary>Claude Code says a command it started in the background is still running.</summary>
    public bool HasBackgroundCommand => IsRunning && Session?.StatusText == "shell";

    /// <summary>
    /// The session's turn is over and it takes messages, but work it started is still going on:
    /// sessions under it, or a background command. Its card shows a ring instead of a dot.
    /// </summary>
    public bool IsBackground => SessionActivity.IsBackground(IsRunning && !IsBusy && !IsWaiting,
        HasBackgroundCommand, _belowWorking + _belowStarting);

    /// <summary>
    /// Its parent gave it the work it is on or did last, so what comes next is for the parent to say.
    /// The user can type into it all the same, and then the work is theirs.
    /// </summary>
    public bool WorksForParent
    {
        get => _workFromParent && ParentId is not null;
        internal set => _workFromParent = value;
    }

    /// <summary>What still goes on for the session, for its card; empty when nothing does.</summary>
    public string ActivityText => IsRunning || _belowWorking + _belowStarting + _belowWaiting > 0
        ? SessionActivity.Describe(IsBackground && !WorksForParent, HasBackgroundCommand, _belowWorking, _belowStarting, _belowWaiting)
        : "";

    public bool HasActivity => ActivityText.Length > 0;

    /// <summary>The same without "your turn", for where the status is said already.</summary>
    public string ActivityDetail => IsRunning || _belowWorking + _belowStarting + _belowWaiting > 0
        ? SessionActivity.Describe(false, HasBackgroundCommand, _belowWorking, _belowStarting, _belowWaiting)
        : "";

    /// <summary>The permission mode the agent starts with, in the words of the Agent settings window.</summary>
    public string PermissionLabel => Launch.Permissions is { } id
        && AgentSettings.PermissionModes(Agent).FirstOrDefault(m => m.Id == id) is { } mode
        ? mode.Label : "its own setting";

    /// <summary>The effort the agent starts with, when one is set.</summary>
    public string? EffortText => Launch.Effort;

    /// <summary>When the session last did anything, as far as Agmen can tell.</summary>
    public DateTime? LastActivityAt => _activityAt;

    /// <summary>
    /// The "your turn" alert of a turn that ended while work it started went on, held until that
    /// work is done too. The workspace raises it then.
    /// </summary>
    public bool FinishHeld { get; set; }

    private bool _typedNotSent;
    private DateTime? _activityAt;

    /// <summary>
    /// A message Agmen typed in is still waiting in the session's prompt: the session hasn't
    /// started a turn or done anything since, or Agmen left it unsent because someone typed in the
    /// tab meanwhile. <see cref="PressEnter"/> sends it.
    /// </summary>
    public bool MessageNotSent => IsRunning && !IsBusy && !IsWaiting
        && (_typedNotSent || SessionActivity.NotSent(_deliveredAt, _activityAt, DateTime.Now));

    /// <summary>Press Enter in the session's prompt, to send a message that is waiting there.</summary>
    public void PressEnter()
    {
        if (State != TabState.Running || Terminal?.ConPTYTerm is not { } term) return;
        term.WriteToTerm("\r");
        Log.Write($"tab {ShortId}: Enter pressed from Agmen for a message that wasn't sent");
        _typedNotSent = false;
        _userDraft = false;
        if (_deliveredAt is not null) _deliveredAt = DateTime.Now;
        Raise(string.Empty);
        RaiseQueue();
    }

    /// <summary>The messages waiting to be typed in, oldest first.</summary>
    public IReadOnlyList<OutboxMessage> Queued => _outbox;

    public string StatusText => State switch
    {
        TabState.Pending => "queued",
        TabState.Starting => "starting…",
        TabState.Ended or TabState.Failed => StateNote ?? "ended",
        _ when IsBackground => WorksForParent ? "work still running" : "your turn, work still running",
        _ when AsksTrust => "waiting",
        _ => Session?.StatusText switch
        {
            null => "running",
            "shell" => "idle · background command running",
            var s => s,
        },
    };

    public string DetailLine
    {
        get
        {
            var place = IsPrimary ? "orchestrator" : FolderLeaf;
            var model = Session?.ModelText;
            return IsRunning && !string.IsNullOrEmpty(model) ? $"{place} · {model}" : $"{place} · {StatusText}";
        }
    }

    public string BranchText => Session?.BranchText ?? "";
    public string Elapsed => IsRunning ? Session?.Elapsed ?? "" : "";

    public bool NeedsAttention
    {
        get => _needsAttention;
        set
        {
            if (_needsAttention == value) return;
            _needsAttention = value;
            if (!value) _attentionKind = null;
            Raise();
            Raise(nameof(AttentionText));
        }
    }

    /// <summary>
    /// Keep the badge true. "Your turn" goes once the session works again, or work it started does, and
    /// a question once the agent isn't asking it any more, as when it was answered on a phone. A question
    /// the user saw and left open shows again when they look elsewhere.
    /// </summary>
    public void RefreshBadge(bool workGoesOn, bool inView)
    {
        var question = AsksTrust ? "trust" : "waiting";
        if (!NeedsAttention)
        {
            if (IsWaiting && !inView) Flag(question);
        }
        else if (_attentionKind is "waiting" or "trust")
        {
            if (!IsWaiting) NeedsAttention = false;
            else if (_attentionKind != question) Flag(question);   // it asks the next thing
        }
        else if (_attentionKind is "finished" or null && workGoesOn) NeedsAttention = false;
    }

    public string AttentionText => _attentionKind switch
    {
        "waiting" => "needs input",
        "trust" => "trust folder?",
        "workflow" => "workflow",
        "ended" => "ended",
        _ => "your turn",
    };

    /// <summary>What the session is working on, as the user color-coded it.</summary>
    public TabCategory Category
    {
        get => _category;
        set
        {
            if (_category == value) return;
            _category = value;
            Raise(string.Empty);
        }
    }

    public bool HasCategory => _category != TabCategory.None;
    public Brush? CategoryBrush => TabCategories.BrushFor(_category);
    public string CategoryLabel => TabCategories.Label(_category);
    public Brush TitleBrush => CategoryBrush ?? TabCategories.DefaultText;

    public string Tooltip =>
        (IsPrimary ? $"Primary session ({AgentProfiles.DisplayName(Agent)}): reads and directs your other sessions" : $"{Title} ({AgentProfiles.DisplayName(Agent)})")
        + (HasCategory ? $"  [{CategoryLabel}]" : "")
        + (_parentTitle is not null ? $"\nchild of {_parentTitle}" : "")
        + (_childCount > 0 ? $"\n{_childCount} child session{(_childCount == 1 ? "" : "s")}" : "")
        + (HasNote ? $"\n{Note}" : "")
        + (_toolsMissing is not null ? $"\n{_toolsMissing}" : "")
        + $"\n{Cwd}\nsession {SessionId ?? "(new, not registered yet)"}" + (Pid > 0 ? $"\npid {Pid}" : "")
        + "\nRight-click to color-code or for more actions";

    /// <summary>Re-evaluate everything the card shows, e.g. so elapsed time ticks.</summary>
    public void Refresh() => Raise(string.Empty);

    private string ShortId => Id.ToString()[..8];

    // ------------------------------------------------------------ helpers

    private static string Quote(string path) => path.Contains(' ') ? "\"" + path + "\"" : path;

    /// <summary>Quote one argument by the usual Windows command-line rules, so any text survives intact.</summary>
    internal static string QuoteArg(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\r', '"' }) < 0) return arg;
        var sb = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
            else sb.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }

    private static HwndHost? FindHwndHost(DependencyObject root)
    {
        if (root is HwndHost host) return host;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindHwndHost(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
}
