using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Agmen.Agents;
using Agmen.Flows;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen;

/// <summary>
/// Session workflows. Any session can hold one: its steps run as child sessions, and Agmen
/// carries results between them along the workflow's links. <see cref="FlowEngine"/> decides
/// what happens next; here its decisions become sessions, messages and questions to the user.
/// </summary>
public partial class WorkspaceWindow
{
    /// <summary>How long a step's session rests before the turn counts as over.</summary>
    private static readonly TimeSpan FlowSettle = TimeSpan.FromSeconds(4);

    // The steps whose session is being started, switched or restarted right now.
    private readonly HashSet<(Guid Host, string Node)> _flowStarting = new();

    /// <summary>A workflow or its run changed, with the session it belongs to.</summary>
    internal event Action<Guid>? FlowChanged;

    // ------------------------------------------------------------ finding things

    internal FlowState? FlowOf(Guid host) => _state.Flows?.GetValueOrDefault(host);

    /// <summary>The step a session is, and the workflow it belongs to.</summary>
    internal (HostedTab Host, FlowState Flow, FlowNode Node)? NodeOf(HostedTab tab) =>
        tab.FlowHost is { } hostId && _tabs.FirstOrDefault(t => t.Id == hostId) is { } host
        && FlowOf(hostId) is { } flow && flow.Definition.Node(tab.FlowNode) is { } node ? (host, flow, node) : null;

    /// <summary>The session that is a step now, if it's open.</summary>
    internal HostedTab? NodeTab(Guid host, string node) => _tabs.FirstOrDefault(t => t.FlowHost == host && t.FlowNode == node);

    /// <summary>Why an agent can't run a step here, or null when it can.</summary>
    internal static string? CannotRun(AgentKind agent)
    {
        var name = AgentProfiles.DisplayName(agent);
        if (!AgentProfiles.IsInstalled(agent)) return $"{name} isn't installed.";
        if (AgentConnect.Connectable.Contains(agent) && AgentConnect.StateOf(agent) != AgentConnect.State.Connected)
            return $"{name} isn't connected to this copy of Agmen, so it couldn't take its work or hand it back. Use Connect agents… on the + menu, or give the step another agent.";
        return null;
    }

    private static string? FolderOf(HostedTab host, FlowNode node)
    {
        if (node.Folder is null) return host.Cwd;
        try
        {
            var folder = Path.GetFullPath(node.Folder, host.Cwd);
            return Directory.Exists(folder) ? folder : null;
        }
        catch (ArgumentException) { return null; }
    }

    // ------------------------------------------------------------ changing it

    /// <summary>Give a session a workflow, or replace the one it has. A run under way goes on with the new one.</summary>
    internal void SetFlow(HostedTab host, FlowDefinition definition)
    {
        if (NodeOf(host) is { } part) throw new FlowError($"{host.Title} is a step of {part.Host.Title}'s workflow, so it can't hold one of its own.");
        var flows = _state.Flows ??= new();
        if (!flows.TryGetValue(host.Id, out var flow)) flows[host.Id] = flow = new FlowState();
        // A finished run of another workflow says nothing about this one.
        if (flow.Run is { Open: false } old && old.Nodes.Keys.All(id => definition.Node(id) is null)) flow.Run = null;
        flow.Definition = definition;
        Log.Write($"workflow: {host.Title} has '{definition.Name}' with {definition.Nodes.Count} steps");
        FlowEdited(host.Id);
    }

    /// <summary>The definition was edited: sessions of steps that are gone become ordinary children, and the run adapts.</summary>
    internal void FlowEdited(Guid hostId)
    {
        if (FlowOf(hostId) is not { } flow) return;
        foreach (var tab in _tabs.Where(t => t.FlowHost == hostId && flow.Definition.Node(t.FlowNode) is not { IsSession: true }).ToList())
        {
            (tab.FlowHost, tab.FlowNode, tab.Limits) = (null, null, null);
            ShowRole(tab);
        }
        if (flow.Run is null) FlowUpdated(hostId);
        else FlowDo(hostId, e => e.Reconcile());
    }

    internal void RemoveFlow(HostedTab host)
    {
        if (FlowOf(host.Id) is not { } flow) return;
        if (flow.Run is { Open: true }) FlowStop(host.Id);
        _state.Flows!.Remove(host.Id);
        foreach (var tab in _tabs.Where(t => t.FlowHost == host.Id).ToList())
        {
            (tab.FlowHost, tab.FlowNode, tab.Limits) = (null, null, null);
            ShowRole(tab);
        }
        FlowUpdated(host.Id);
    }

    /// <summary>Save, and show the change on the page and the cards.</summary>
    internal void FlowUpdated(Guid hostId)
    {
        RequestSave();
        foreach (var tab in _tabs.Where(t => t.Id == hostId || t.FlowHost == hostId)) ShowRole(tab);
        FlowChanged?.Invoke(hostId);
    }

    // ------------------------------------------------------------ running it

    /// <summary>Let the run take a step, then do what follows from it.</summary>
    internal T FlowDo<T>(Guid hostId, Func<FlowEngine, T> work)
    {
        var flow = FlowOf(hostId) ?? throw new FlowError("This session has no workflow.");
        var engine = new FlowEngine(flow);
        int logged = flow.Run?.Log.Count ?? 0;
        var run = flow.Run;
        try { return work(engine); }
        finally
        {
            foreach (var e in flow.Run?.Log.Skip(flow.Run == run ? logged : 0) ?? []) Log.Write($"workflow: {e.Text}");
            foreach (var effect in engine.Effects) Carry(hostId, flow, effect);
            FlowUpdated(hostId);
        }
    }

    internal void FlowDo(Guid hostId, Action<FlowEngine> work) => FlowDo(hostId, e => { work(e); return true; });

    /// <summary>Start a run, once everything it needs is there.</summary>
    internal void FlowStart(HostedTab host, string task)
    {
        var flow = FlowOf(host.Id) ?? throw new FlowError("This session has no workflow yet.");
        var def = flow.Definition;
        foreach (var node in def.Nodes.Where(n => n.IsSession))
        {
            if (CannotRun(node.AgentKind) is { } why) throw new FlowError($"{node.Name}: {why}");
            if (FolderOf(host, node) is null) throw new FlowError($"{node.Name}: its folder '{node.Folder}' isn't there.");
        }
        if (DepthOf(host) >= MaxDepth) throw new FlowError($"{host.Title} is already {MaxDepth} levels deep, so it can't have steps under it.");
        int others = ChildrenOf(host).Count(t => !t.IsEnded && t.FlowHost != host.Id), steps = def.Nodes.Count(n => n.IsSession);
        if (others + steps > MaxChildren)
            throw new FlowError($"The workflow needs {steps} sessions, and a session may have {MaxChildren} children. {host.Title} has {others} others open.");
        FlowDo(host.Id, e =>
        {
            e.Start(task);
            // Sessions that were there before: the run counts only the tokens they use from here on.
            foreach (var (_, tab) in MeteredTabs(host.Id))
                if (UsageOf(tab) is { } now) e.MeterFrom(now.Session, now.Usage);
                else if (tab.SessionId is { Length: > 0 } id) e.MeterFrom(id, null);
        });
    }

    /// <summary>Stop the run, and interrupt the steps that are working.</summary>
    internal void FlowStop(Guid hostId)
    {
        var working = FlowOf(hostId)?.Run?.Nodes.Where(n => n.Value.State == FlowNodeRun.Working).Select(n => NodeTab(hostId, n.Key)).OfType<HostedTab>().ToList() ?? [];
        FlowDo(hostId, e => e.Stop());
        foreach (var tab in working)
        {
            tab.DropMessages(m => m.Text.StartsWith(FlowBrief.Tag, StringComparison.Ordinal));
            if (tab.IsBusy) tab.Interrupt();
        }
    }

    private void Carry(Guid hostId, FlowState flow, FlowEffect effect)
    {
        var host = _tabs.FirstOrDefault(t => t.Id == hostId);
        switch (effect.Kind)
        {
            case FlowEffectKind.Begin:
                // After the tool call that led here has been answered.
                Dispatcher.BeginInvoke(() => BeginStep(hostId, effect.Node));
                break;
            case FlowEffectKind.Remind when NodeTab(hostId, effect.Node) is { } tab && flow.Definition.Node(effect.Node) is { } node:
                Tell(tab, FlowBrief.Remind(node));
                break;
            case FlowEffectKind.Answer when NodeTab(hostId, effect.Node) is { } tab && flow.Run?.Node(effect.Node) is { State: FlowNodeRun.Working or FlowNodeRun.Attention }:
                Tell(tab, FlowBrief.Answer(flow.Definition, effect.Result!));
                break;
            case FlowEffectKind.AskUser when host is not null:
                FlowAlert(host, $"{flow.Definition.Name}: {flow.Definition.Node(effect.Node)?.Name} needs you.");
                break;
            case FlowEffectKind.Limit when host is not null && flow.Definition.Gadget(effect.Node) is { } gadget:
                FlowAlert(host, $"{flow.Definition.Name}: {gadget.Name} reached its limit, {gadget.InWords(flow.Definition, flow.Run)}."
                                + (gadget.AtLimit == FlowGadget.Pause ? " The run is paused." : ""));
                break;
            case FlowEffectKind.Ended when host is not null && flow.Run is { } run:
                var why = run.Log.LastOrDefault()?.Text ?? "";
                Log.Write($"workflow: '{flow.Definition.Name}' of {host.Title} is {run.State}");
                if (why == "Stopped by you") break;
                FlowAlert(host, $"{flow.Definition.Name}: {why.TrimEnd('.')}.");
                if (!host.IsEnded) host.Enqueue(new OutboxMessage { Text = Report(flow, run, why), Origin = "agmen", Key = "workflow" });
                break;
        }

        static string Report(FlowState flow, FlowRun run, string why)
        {
            var results = string.Join("\n\n", FlowEngine.Final(flow).Select(r => FlowBrief.Render(flow.Definition, r, heading: true)));
            if (results.Length > 6000) results = results[..6000] + "\n(cut here)";
            return $"{FlowBrief.Tag} The workflow '{flow.Definition.Name}' that this session holds is over. {why}.\n"
                   + $"Its task: {(run.Task.Length > 300 ? run.Task[..300] + "..." : run.Task)}\n\n{results}\n\n"
                   + "get_workflow shows what every step handed back. Tell the user the result in a few lines. Don't start another run unless they ask.";
        }
    }

    private void FlowAlert(HostedTab host, string text)
    {
        if (IsActive && host == SelectedTab && host is { ShowsSide: true, SideIsFlow: true }) return;
        host.Flag("workflow");
        if (IsActive) return;
        Flash();
        if (Notifications) RaiseNotify(text, host);
    }

    /// <summary>Type a workflow message into a step's session, starting the session again when it has ended.</summary>
    private void Tell(HostedTab tab, string text)
    {
        tab.FlowTurnsSeen = tab.TurnsEnded;
        tab.Enqueue(new OutboxMessage { Text = text, Origin = "parent", ReportTo = tab.FlowHost });
        if (tab.IsEnded) ResumeTab(tab);
        else tab.TryDeliver();
    }

    /// <summary>
    /// Give a step's session its pass. The session is started the first time. Later it is kept,
    /// replaced by a new one when the step starts fresh, switched when the step has another agent
    /// now, or restarted when its settings changed.
    /// </summary>
    private async void BeginStep(Guid hostId, string nodeId)
    {
        if (!_flowStarting.Add((hostId, nodeId))) return;
        try
        {
            if (Current() is not { } at) return;
            var (host, flow, node, n) = at;
            int pass = n.Passes;
            var agent = node.AgentKind;
            if (CannotRun(agent) is { } why) throw new FlowError(why);
            var folder = FolderOf(host, node) ?? throw new FlowError($"Its folder '{node.Folder}' isn't there.");

            var tab = NodeTab(hostId, nodeId);
            bool replace = tab is not null && (node.Fresh && tab.FlowPass is not null || !string.Equals(tab.Cwd, folder, StringComparison.OrdinalIgnoreCase));
            bool change = tab is not null && (replace || tab.Agent != agent || tab.LaunchedWith != Signature(node) && !tab.IsEnded);
            if (change && !await ComesToRest(tab!))
                throw new FlowError("Its session is still busy with something else. Wait until it rests or stop it, then do the pass again.");
            if (Current() is null || n.Passes != pass) return;

            bool shown = false;
            if (replace)
            {
                shown = tab == SelectedTab;
                Retire(tab!);
                tab = null;
            }
            if (tab is not null && tab.Agent != agent)
            {
                await ContinueWithAsync(tab, agent);
                tab = NodeTab(hostId, nodeId);
                if (tab?.Agent != agent) throw new FlowError($"Couldn't switch its session to {AgentProfiles.DisplayName(agent)}. agmen.log says why.");
                if (Current() is null) return;
            }
            else if (tab is { IsEnded: false } && tab.LaunchedWith != Signature(node))
            {
                if (!await tab.StopForRestartAsync(TimeSpan.FromSeconds(5))) throw new FlowError("Its session didn't stop for its new settings.");
                if (Current() is null || !_tabs.Contains(tab)) return;
                StartTab(tab);
            }

            var kick = FlowBrief.Kick(flow.Definition, node, n);
            if (tab is null)
            {
                if (ChildrenOf(host).Count(t => !t.IsEnded) >= MaxChildren)
                    throw new FlowError($"{host.Title} already has {MaxChildren} running children. Close one, then do the pass again.");
                tab = NewChildTab(host, agent, folder, FreeName(SessionName(node)), kick, null, null, null);
                (tab.FlowHost, tab.FlowNode, tab.FlowPass) = (hostId, nodeId, pass);
                ShowRole(tab);
                AddTab(tab, select: shown);
                StartTab(tab);
                Log.Write($"workflow: {host.Title} started {tab.Title} ({AgentProfiles.DisplayName(agent)}) for {node.Name}");
                if (tab.IsEnded) throw new FlowError(tab.StateNote ?? "Its session didn't start.");
            }
            else
            {
                tab.FlowPass = pass;
                Tell(tab, kick);
                if (tab.IsEnded) throw new FlowError(tab.StateNote ?? "Its session didn't start.");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"workflow: couldn't give {nodeId} its work: {ex.Message}");
            if (FlowOf(hostId)?.Run is { Open: true }) FlowDo(hostId, e => e.NeedAttention(nodeId, ex.Message));
        }
        finally
        {
            _flowStarting.Remove((hostId, nodeId));
            FlowChanged?.Invoke(hostId);
        }

        (HostedTab Host, FlowState Flow, FlowNode Node, FlowNodeRun Run)? Current() =>
            _tabs.FirstOrDefault(t => t.Id == hostId) is { } h && FlowOf(hostId) is { Run: { State: FlowRun.Running } r } f
            && f.Definition.Node(nodeId) is { IsSession: true } d && r.Node(nodeId) is { State: FlowNodeRun.Working } s ? (h, f, d, s) : null;
    }

    private static string SessionName(FlowNode node)
    {
        var name = Regex.Replace(node.Name.Trim().ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('-', '.');
        return name.Length == 0 ? node.Id : name.Length > 40 ? name[..40].Trim('-', '.') : name;
    }

    /// <summary>Wait until a session can be replaced: its turn is over and nothing is on its way in.</summary>
    private async Task<bool> ComesToRest(HostedTab tab)
    {
        for (int i = 0; i < 60; i++)
        {
            if (!_tabs.Contains(tab) || tab.IsEnded || tab.SwapBlockReason() is null) return true;
            await Task.Delay(500);
        }
        return false;
    }

    /// <summary>Close a step's earlier session and keep its conversation in History.</summary>
    private void Retire(HostedTab tab)
    {
        tab.LearnSessionId();
        foreach (var child in ChildrenOf(tab)) child.ParentId = tab.ParentId;
        if (tab.SessionId is { } id)
            SessionHistory.Record([new HistoryEntry(tab.Id, AgentProfiles.Id(tab.Agent), tab.Cwd, id, tab.Title, DateTimeOffset.Now,
                tab.ParentId, ParentOf(tab)?.Title, tab.HasCategory ? tab.Category.ToString() : null, tab.HasNote ? tab.Note : null, tab.HandoffId)]);
        RememberNativeHandoff(tab);
        tab.Stop();
        if (tab.Terminal is { } ctl) TerminalHost.Children.Remove(ctl);
        _tabs.Remove(tab);
        ReorderTree();
        RefreshTree();
        Log.Write($"workflow: closed {tab.Title} ({tab.SessionId}) for a fresh session");
    }

    /// <summary>
    /// Do a step's pass again now, with its present settings: a working session is interrupted
    /// first. With no work under way, the step gets another pass from the latest results.
    /// </summary>
    internal async Task RedoStep(Guid hostId, string nodeId)
    {
        if (NodeTab(hostId, nodeId) is { } tab && FlowOf(hostId)?.Run?.Node(nodeId).Active == true) await Quiet(tab);
        FlowDo(hostId, e => e.RunFrom(nodeId));
    }

    /// <summary>Switch a step's session to the step's agent now instead of at its next pass.</summary>
    internal async Task SwitchStepNow(Guid hostId, string nodeId)
    {
        if (FlowOf(hostId) is not { } flow || flow.Definition.Node(nodeId) is not { IsSession: true } node || NodeTab(hostId, nodeId) is not { } tab) return;
        if (CannotRun(node.AgentKind) is { } why) throw new FlowError(why);
        if (flow.Run is { Open: true } run && run.Node(nodeId).State is FlowNodeRun.Working or FlowNodeRun.Attention)
        {
            await RedoStep(hostId, nodeId);
            return;
        }
        if (tab.SwapBlockReason() is { } reason) throw new FlowError(reason);
        await ContinueWithAsync(tab, node.AgentKind);
        FlowUpdated(hostId);
    }

    /// <summary>Interrupt a session's turn. One that doesn't stop within a few seconds is ended; its conversation is kept.</summary>
    private async Task Quiet(HostedTab tab)
    {
        tab.DropMessages(m => m.Text.StartsWith(FlowBrief.Tag, StringComparison.Ordinal));
        if (tab.IsEnded || !tab.IsBusy && !tab.IsWaiting) return;
        tab.Interrupt();
        for (int i = 0; i < 20 && (tab.IsBusy || tab.IsWaiting); i++) await Task.Delay(400);
        if (!tab.IsBusy && !tab.IsWaiting) return;
        Log.Write($"workflow: {tab.Title} didn't stop when interrupted, so Agmen ended it");
        tab.Stop();
        for (int i = 0; i < 20 && !tab.IsEnded; i++) await Task.Delay(300);
    }

    /// <summary>After every poll: notice steps whose session ended, or ended its turn without handing anything back.</summary>
    private void FlowTick()
    {
        if (_state.Flows is null) return;
        foreach (var (hostId, flow) in _state.Flows.ToList())
        {
            MeterFlow(hostId, flow);
            if (flow.Run is not { Open: true } run || _tabs.All(t => t.Id != hostId)) continue;
            foreach (var (id, n) in run.Nodes.ToList())
            {
                if (n.State != FlowNodeRun.Working || _flowStarting.Contains((hostId, id)) || DateTimeOffset.Now - n.Since < FlowSettle) continue;
                if (NodeTab(hostId, id) is not { } tab)
                {
                    FlowDo(hostId, e => e.NeedAttention(id, "Its session was closed."));
                    continue;
                }
                if (tab.IsEnded)
                {
                    FlowDo(hostId, e => e.NeedAttention(id, $"Its session ended: {tab.StateNote ?? "no reason given"}."));
                    continue;
                }
                if (tab.TurnsEnded <= tab.FlowTurnsSeen || tab.MessageUnderWay || !tab.AtRestFor(FlowSettle)
                    || tab.HasBackgroundCommand || RunningBelow(tab)) continue;
                tab.FlowTurnsSeen = tab.TurnsEnded;
                // After a turn the user started, the user is talking to it: say nothing.
                if (tab.TurnStartedBy == "parent") FlowDo(hostId, e => e.TurnEnded(id));
            }
        }
    }

    // ------------------------------------------------------------ tokens

    /// <summary>The sessions whose tokens a run counts, each with the step it counts for: the steps' own, those under them, and the workflow's.</summary>
    private IEnumerable<(string Step, HostedTab Tab)> MeteredTabs(Guid hostId)
    {
        foreach (var tab in _tabs.Where(t => t.FlowHost == hostId && t.FlowNode is not null))
            foreach (var t in DescendantsOf(tab).Prepend(tab)) yield return (tab.FlowNode!, t);
        if (_tabs.FirstOrDefault(t => t.Id == hostId) is { } host) yield return (FlowGadget.Session, host);
    }

    private static (string Session, FlowUsage Usage)? UsageOf(HostedTab tab) =>
        tab.Session?.Info is { SessionId.Length: > 0 } i && i.InputTokens + i.CachedTokens + i.OutputTokens > 0
            ? (i.SessionId, new(i.InputTokens, i.CachedTokens, i.OutputTokens)) : null;

    /// <summary>Count what the run's sessions used since the last poll. A last reply may be recorded just after the run ended.</summary>
    private void MeterFlow(Guid hostId, FlowState flow)
    {
        if (flow.Run is not { } run || !run.Open && DateTimeOffset.Now - run.EndedAt > TimeSpan.FromSeconds(30)) return;
        var engine = new FlowEngine(flow);
        bool more = false;
        foreach (var (step, tab) in MeteredTabs(hostId).ToList())
            if (UsageOf(tab) is { } now) more |= engine.Meter(step, now.Session, now.Usage);
        if (!more) return;
        engine.Metered();
        // Each save waits for a quiet moment, which counting every few seconds must not put off.
        if (!_saveTimer.IsEnabled) RequestSave();
        if (engine.Effects.Count == 0) return;
        foreach (var effect in engine.Effects)
        {
            Log.Write($"workflow: {run.Log.LastOrDefault()?.Text}");
            Carry(hostId, flow, effect);
        }
        FlowUpdated(hostId);
    }

    // ------------------------------------------------------------ settings at every start

    /// <summary>What a step's session starts with, so a change is noticed at the next pass.</summary>
    internal static string Signature(FlowNode node) => $"{node.Model}|{node.Effort}|{JsonSerializer.Serialize(node.Tools)}";

    /// <summary>A step's session always starts with the step's present model, effort and tools.</summary>
    private void PrepareFlow(HostedTab tab)
    {
        if (NodeOf(tab) is not { } part)
        {
            tab.Limits = null;
            return;
        }
        // Another agent's model means nothing to this one; that session is about to be switched.
        bool own = part.Node.AgentKind == tab.Agent;
        (tab.LaunchModel, tab.LaunchEffort) = own ? (part.Node.Model, part.Node.Effort) : (null, null);
        tab.Limits = part.Node.Tools;
        tab.LaunchedWith = Signature(part.Node);
    }

    /// <summary>At startup, forget workflows whose session is gone for good and pause runs that were under way.</summary>
    private void RestoreFlows()
    {
        if (_state.Flows is not { } flows) return;
        var known = _state.Tabs.Select(t => t.Id).Concat(SessionHistory.Load().Select(h => h.TabId)).ToHashSet();
        foreach (var gone in flows.Keys.Where(id => !known.Contains(id)).ToList()) flows.Remove(gone);
        foreach (var flow in flows.Values) new FlowEngine(flow).AfterRestart();
    }

    // ------------------------------------------------------------ the page

    /// <summary>The card's line for a session that holds a workflow or is a step of one.</summary>
    private string FlowLine(HostedTab tab)
    {
        if (NodeOf(tab) is { } part)
            return (part.Node.Kind == FlowNode.Gate ? "◇ Gate" : "○ Step") + (part.Flow.Run?.Nodes.GetValueOrDefault(part.Node.Id) is { Passes: > 1 } n ? $"  ·  pass {n.Passes}" : "");
        if (FlowOf(tab.Id) is not { } flow) return "";
        if (flow.Run is not { } run) return $"⛭ {flow.Definition.Name}";
        bool asks = run.Open && (run.AtLimit.Count > 0 || run.Gadgets.Values.Any(g => g.Holds) || run.Nodes.Values.Any(n => n.State is FlowNodeRun.Asking or FlowNodeRun.Attention));
        return $"⛭ {flow.Definition.Name}  ·  {(asks ? "needs you" : run.State)}";
    }

    /// <summary>Show the selected session's workflow in place of its terminal, or go back.</summary>
    internal void ShowFlow(HostedTab tab, bool show, string? node = null, bool? both = null)
    {
        tab.ShowsSide = show;
        if (show) tab.SideIsFlow = true;
        tab.ShowsBoth = show && (both ?? tab.ShowsBoth);
        if (SelectedTab != tab) Select(tab);
        ShowSelected();
        if (show && node is not null) FlowPage.SelectNode(node);
        UpdateChrome();
        FocusSelectedTerminalSoon();
    }

    /// <summary>Show the selected session's inspector in place of its terminal, or beside it, or go back.</summary>
    internal void ShowInspector(HostedTab tab, bool show, bool? both = null, string? section = null)
    {
        tab.ShowsSide = show;
        if (show) tab.SideIsFlow = false;
        tab.ShowsBoth = show && (both ?? tab.ShowsBoth);
        if (SelectedTab != tab) Select(tab);
        ShowSelected();
        if (show && section is not null) InspectorPage.ShowSection(section);
        UpdateChrome();
        FocusSelectedTerminalSoon();
    }

    /// <summary>The page shown in a session's terminal's place: its workflow, while workflows are on, or its inspector.</summary>
    private FrameworkElement? SidePage(HostedTab tab) =>
        !tab.ShowsSide ? null : tab.SideIsFlow && FlowFeature.Enabled ? FlowPage : InspectorPage;

    /// <summary>The selected session's terminal, or its inspector or workflow. Every other terminal is hidden.</summary>
    private void ShowSelected()
    {
        var selected = SelectedTab;
        foreach (var t in _tabs)
            if (t.Terminal is { } ctl) ctl.Visibility = t == selected && t.ShowsTerminal ? Visibility.Visible : Visibility.Hidden;
        var page = selected is null || PageShown ? null : SidePage(selected);
        if (page == FlowPage) FlowPage.Show(selected!);
        if (page == InspectorPage) InspectorPage.Show(selected!);
        FlowPage.Visibility = page == FlowPage ? Visibility.Visible : Visibility.Collapsed;
        InspectorPage.Visibility = page == InspectorPage ? Visibility.Visible : Visibility.Collapsed;
        PlaceBoth();
    }

    // ---- the workflow and the terminal together

    private const double DividerSize = 6;

    private bool FlowBeside => _state.FlowBeside ?? TerminalHost.ActualWidth >= 1700;

    /// <summary>
    /// Divide the room between the selected session's workflow and its terminal. The terminal is
    /// moved by its own margin, so the hidden ones of other sessions keep their size.
    /// </summary>
    private void PlaceBoth()
    {
        var tab = SelectedTab;
        bool both = tab is { ShowsSide: true, ShowsBoth: true } && !PageShown && TerminalHost.ActualWidth > 0;
        bool beside = FlowBeside;
        double room = beside ? TerminalHost.ActualWidth : TerminalHost.ActualHeight;
        double least = Math.Min(beside ? 320 : 150, room * 0.4);
        double size = Math.Round(Math.Clamp(room * (_state.FlowShare ?? (beside ? 0.55 : 0.6)), least, Math.Max(least, room - least)));
        BothDivider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        FlowPage.Margin = InspectorPage.Margin = !both ? default : beside ? new Thickness(0, 0, room - size, 0) : new Thickness(0, 0, 0, room - size);
        if (both)
        {
            BothDivider.Cursor = beside ? System.Windows.Input.Cursors.SizeWE : System.Windows.Input.Cursors.SizeNS;
            (BothDivider.Width, BothDivider.Height) = beside ? (DividerSize, double.NaN) : (double.NaN, DividerSize);
            BothDivider.HorizontalAlignment = beside ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Stretch;
            BothDivider.VerticalAlignment = beside ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            BothDivider.Margin = beside ? new Thickness(size, 0, 0, 0) : new Thickness(0, size, 0, 0);
        }
        if (tab?.Terminal is { } ctl)
            ctl.Margin = !both ? default : beside ? new Thickness(size + DividerSize, 0, 0, 0) : new Thickness(0, size + DividerSize, 0, 0);
    }

    private void OnTerminalAreaSized(object sender, SizeChangedEventArgs e) => PlaceBoth();

    private void OnBothDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        double room = FlowBeside ? TerminalHost.ActualWidth : TerminalHost.ActualHeight;
        if (room < 1) return;
        double at = FlowBeside ? BothDivider.Margin.Left + e.HorizontalChange : BothDivider.Margin.Top + e.VerticalChange;
        _state.FlowShare = Math.Clamp(at / room, 0.1, 0.9);
        PlaceBoth();
    }

    private void OnBothDragged(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => RequestSave();

    /// <summary>Show both, or with both shown already, put them side by side instead of one above the other.</summary>
    private void OnBothViewClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not { } tab) return;
        if (tab is { ShowsSide: true, ShowsBoth: true })
        {
            (_state.FlowBeside, _state.FlowShare) = (!FlowBeside, null);
            RequestSave();
        }
        if (tab.SideIsFlow && FlowFeature.Enabled) ShowFlow(tab, true, both: true);
        else ShowInspector(tab, true, both: true);
    }

    private void UpdateFlowButtons(HostedTab? tab)
    {
        bool step = FlowFeature.Enabled && tab is not null && NodeOf(tab) is not null;
        SessionViewButton.Visibility = tab is null || step ? Visibility.Collapsed : Visibility.Visible;
        InspectorViewButton.Visibility = SessionViewButton.Visibility;
        FlowViewButton.Visibility = tab is null || !FlowFeature.Enabled ? Visibility.Collapsed : Visibility.Visible;
        BothViewButton.Visibility = SessionViewButton.Visibility;
        if (tab is null) return;
        bool flow = tab.SideIsFlow && FlowFeature.Enabled;
        string side = flow ? "workflow" : "inspector";
        SessionViewButton.Tag = tab.ShowsSide ? null : "selected";
        InspectorViewButton.Tag = tab is { ShowsSide: true, ShowsBoth: false } && !flow ? "selected" : null;
        FlowViewButton.Tag = tab is { ShowsSide: true, ShowsBoth: false } && flow ? "selected" : null;
        BothViewButton.Tag = tab is { ShowsSide: true, ShowsBoth: true } ? "selected" : null;
        BothViewButton.ToolTip = !tab.ShowsBoth ? (flow ? "Show the workflow and this session together, to change it by talking to the session" : "Show the inspector and this session together")
            : FlowBeside ? $"Put the session below the {side}" : $"Put the session beside the {side}";
        if (!FlowFeature.Enabled) return;
        FlowViewButton.Content = step ? "◂  Workflow" : "Workflow";
        FlowViewButton.ToolTip = step ? $"Show this step in {NodeOf(tab)!.Value.Host.Title}'s workflow"
            : FlowOf(tab.Id) is { } flowState ? $"Show this session's workflow, {flowState.Definition.Name}" : "Turn this session into a workflow of child sessions";
    }

    private void OnSessionViewClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is { } tab) ShowFlow(tab, false);
    }

    private void OnInspectorViewClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is { } tab) ShowInspector(tab, true, both: false);
    }

    private void OnFlowViewClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not { } tab) return;
        if (NodeOf(tab) is { } part) ShowFlow(part.Host, true, part.Node.Id);
        else ShowFlow(tab, true, both: false);
    }

    internal void FlowNotice(string text) => Notice(text);

    internal bool FlowConfirm(string text, string caption) => Confirm(text, caption);
}
