using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Orchestration;
using Agmen.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using TextBox = System.Windows.Controls.TextBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;

namespace Agmen;

/// <summary>
/// Moving and copying sessions to other workspaces. A move takes the session and the sessions under
/// it: they stop here and resume there, in the same conversations. A copy starts a new session there
/// that inherits this one's conversation, and this one carries on. Each workspace is a process of
/// its own, so they pass notes through their mailbox folders.
/// </summary>
public partial class WorkspaceWindow
{
    private const string SessionFormat = "Agmen.Session";
    private readonly DispatcherTimer _mailTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _mailBusy;
    private Point? _pressAt;
    private HostedTab? _pressed;

    private sealed record DraggedSession(string Family, string Workspace, Guid Tab, string Title);

    private void InitMailbox()
    {
        _mailTimer.Tick += async (_, _) => await ReadMailAsync();
        _mailTimer.Start();
    }

    private async Task ReadMailAsync()
    {
        if (_mailBusy || _allowClose) return;
        _mailBusy = true;
        try
        {
            foreach (var (file, note) in SessionTransfer.Waiting(AppPaths.DataDir))
            {
                if (note.Kind == TransferNote.Arrive)
                {
                    try { Receive(note); }
                    catch (Exception ex)
                    {
                        SessionTransfer.PutAside(file, ex);
                        continue;
                    }
                    // Only the note has these sessions until they are saved here.
                    if (SaveNow()) File.Delete(file);
                    continue;
                }
                File.Delete(file);   // a request: once, whatever comes of it
                if (note.Kind == TransferNote.Open) Open(note.Requests ?? []);
                else if (note.Kind == TransferNote.Send && note.To is { } to)
                {
                    if (_tabs.FirstOrDefault(t => t.Id == note.Tab) is { } tab) await TransferAsync(tab, to, note.Copy, open: false);
                    else Log.Write($"transfer: {note.From} asked for a session that isn't here");
                }
            }
        }
        catch (Exception ex) { Log.Write($"transfer: reading the mailbox failed: {ex.Message}"); }
        finally { _mailBusy = false; }
    }

    // ------------------------------------------------------------ sending

    /// <summary>Move a session, with the sessions under it, or copy it, to the workspace <paramref name="to"/>, and open that workspace when asked.</summary>
    internal async Task TransferAsync(HostedTab tab, string to, bool copy, bool open)
    {
        try
        {
            var target = NamedWorkspaces.Remember(SessionTransfer.Workspace(to));
            if (target.Instance.Equals(AppPaths.InstanceName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("It's already in this workspace.");
            if (copy) await CopyToAsync(tab, target);
            else await MoveToAsync(tab, target);
            if (open) NamedWorkspaces.Launch(target.Name);
        }
        catch (Exception ex) { Notice($"Couldn't {(copy ? "copy" : "move")} '{tab.Title}': {ex.Message}"); }
    }

    /// <summary>Why this session can't move, or null when it can.</summary>
    internal string? MoveBlockReason(HostedTab tab)
    {
        if (tab.IsPrimary) return "The primary stays with its workspace. Duplicate it to take its conversation along.";
        var branch = DescendantsOf(tab).Prepend(tab).ToList();
        foreach (var t in branch)
        {
            if (FlowOf(t.Id)?.Run is { Open: true }) return $"'{t.Title}' runs a workflow. Stop the run first.";
            if (t.FlowHost is { } host && branch.All(b => b.Id != host) && FlowOf(host)?.Run is { Open: true })
                return $"'{t.Title}' is a step of a workflow that is running.";
        }
        return null;
    }

    private async Task MoveToAsync(HostedTab tab, WorkspaceIdentity target)
    {
        if (MoveBlockReason(tab) is { } reason) throw new InvalidOperationException(reason);
        var branch = DescendantsOf(tab).Prepend(tab).ToList();
        foreach (var t in branch)
        {
            t.LearnSessionId();
            await BindCodexSessionAsync(t);
        }
        // As they are now: those that run resume there.
        var saved = SessionTransfer.Branch(branch.Select(SavedOf).ToList());
        var flows = branch.Where(t => FlowOf(t.Id) is not null).ToDictionary(t => t.Id, t => FlowOf(t.Id)!);

        var tellParent = NoteForParent(tab, $"The user moved {Orchestrator.NameOf(tab)} to the workspace {target.Name}");
        Notice($"Moving '{tab.Title}' to {target.Name}…");
        var running = branch.Where(t => t.IsRunning).ToList();
        var stopped = await Task.WhenAll(running.Select(t => t.StopForRestartAsync(TimeSpan.FromSeconds(8))));
        try
        {
            if (stopped.Contains(false)) throw new InvalidOperationException("A session didn't stop. Check it, then try again.");
            foreach (var t in branch)
            {
                SessionTransfer.CopyHistory(t.HandoffId, target.DataDir);
                Memory.WorkingMemory.CopyTo(t.Id, t.Id, target.DataDir);
            }
            SessionTransfer.HandOver(new(TransferNote.Arrive, AppPaths.WorkspaceName, saved, flows.Count > 0 ? flows : null),
                WorkspaceSessions.Current, WorkspaceSessions.Of(target), target.DataDir);
        }
        catch
        {
            // They stay here, so they go on here.
            foreach (var (t, _) in running.Zip(stopped).Where(s => s.Second)) StartTab(t);
            throw;
        }

        tellParent?.Invoke();
        int index = _tabs.IndexOf(tab);
        foreach (var t in Enumerable.Reverse(branch))
        {
            t.ReleaseTerminal();
            _tabs.Remove(t);
            _state.Flows?.Remove(t.Id);
        }
        ReorderTree();
        RefreshTree();
        if (_tabs.Skip(Math.Min(index, Math.Max(0, _tabs.Count - 1))).Concat(_tabs.Reverse()).FirstOrDefault(t => !t.HiddenByCollapse) is { } next
            && !PageShown) Select(next);
        UpdateChrome();
        SaveNow();
        Log.Write($"transfer: moved {tab.Title} and {branch.Count - 1} below it to {target.Name}");
        Notice($"Moved '{tab.Title}'{(branch.Count > 1 ? $" and the {branch.Count - 1} under it" : "")} to {target.Name}.");
    }

    private async Task CopyToAsync(HostedTab tab, WorkspaceIdentity target)
    {
        await BindCodexSessionAsync(tab);
        var inherited = tab.HandoffId;
        var path = HandoffTranscript(tab);
        var history = await Task.Run(() => ConversationHistory.Capture(inherited, tab.Agent, path))
                      ?? throw new InvalidOperationException("It has no conversation to copy yet.");
        try
        {
            SessionTransfer.CopyHistory(history, target.DataDir);
            var copy = SessionTransfer.Duplicate(SavedOf(tab), history);
            Memory.WorkingMemory.CopyTo(tab.Id, copy.Id, target.DataDir);
            SessionTransfer.Post(target.DataDir, new(TransferNote.Arrive, AppPaths.WorkspaceName, [copy]));
        }
        finally { ConversationHistory.DiscardCapture(history, inherited); }
        Log.Write($"transfer: copied {tab.Title} to {target.Name}");
        Notice($"Copied '{tab.Title}' to {target.Name}. The copy starts with this conversation, and this one carries on here.");
    }

    // ------------------------------------------------------------ receiving

    private void Receive(TransferNote note)
    {
        var arrived = new List<HostedTab>();
        int index = 0;
        foreach (var saved in note.Tabs ?? [])
        {
            if (_tabs.Any(t => t.Id == saved.Id)) continue;
            if (TabFromSaved(saved with { IsPrimary = false }) is not { } tab)
            {
                SetAside([saved]);
                continue;
            }
            if (tab.Agent == AgentKind.Claude && saved.SessionId is null) tab.LaunchName = saved.Title;
            if (tab.ParentId is { } parent && _tabs.All(t => t.Id != parent)) tab.ParentId = null;
            _tabs.Add(tab);
            arrived.Add(tab);
            if (saved.Ended) tab.MarkEnded(null);
            else ScheduleStart(tab, index++);
        }
        foreach (var (id, flow) in note.Flows ?? [])
            if (arrived.Any(t => t.Id == id)) (_state.Flows ??= new())[id] = flow;
        if (arrived.Count == 0) return;
        foreach (var tab in arrived) ShowRole(tab);
        ReorderTree();
        RefreshTree();
        Select(arrived[0]);
        UpdateChrome();
        Log.Write($"transfer: {arrived.Count} sessions arrived from {note.From}");
        Notice($"'{arrived[0].Title}'{(arrived.Count > 1 ? $" and the {arrived.Count - 1} under it" : "")} came over from {note.From}.");
    }

    // ------------------------------------------------------------ the menu

    private void AddTransferMenuItems(ContextMenu menu)
    {
        var move = new MenuItem { Header = "Move to workspace" };
        var copy = new MenuItem { Header = "Duplicate to workspace" };
        menu.Items.Add(move);
        menu.Items.Add(copy);
        menu.Opened += (_, _) =>
        {
            move.Items.Clear();
            copy.Items.Clear();
            if (SelectedTab is not { } tab) return;
            var blocked = MoveBlockReason(tab);
            move.IsEnabled = blocked is null;
            move.ToolTip = blocked ?? "Stop it here and resume it there, with the sessions under it";
            copy.ToolTip = "Start a new session there that inherits this conversation. This one carries on here.";
            var others = WorkspaceNames().Where(n => !n.Equals(AppPaths.WorkspaceName, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var (parent, isCopy) in new[] { (move, false), (copy, true) })
            {
                var fresh = new MenuItem { Header = "New workspace…" };
                fresh.Click += async (_, _) => await ToNewWorkspaceAsync(tab, isCopy);
                parent.Items.Add(fresh);
                if (others.Count > 0) parent.Items.Add(new Separator());
                foreach (var name in others)
                {
                    var item = new MenuItem { Header = name.Replace("_", "__") };
                    item.Click += async (_, _) => await TransferAsync(tab, name, isCopy, open: true);
                    parent.Items.Add(item);
                }
            }
        };
    }

    private async Task ToNewWorkspaceAsync(HostedTab tab, bool copy)
    {
        var dialog = new NewWorkspaceWindow(tab.Title, copy ? "Duplicate it there" : "Move it there")
        {
            Title = copy ? $"Duplicate '{tab.Title}' to a new workspace" : $"Move '{tab.Title}' to a new workspace",
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        if (IsVisible) dialog.Owner = this;
        if (dialog.ShowDialog() != true) return;
        await TransferAsync(tab, dialog.WorkspaceName, copy, open: true);
    }

    // ------------------------------------------------------------ dragging

    private void OnCardPress(object sender, MouseButtonEventArgs e)
    {
        _pressAt = null;
        _pressed = null;
        for (var d = e.OriginalSource as DependencyObject; d is not null && d != TabList; d = Parent(d))
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase or TextBox) return;
            if (d is ListBoxItem { DataContext: HostedTab tab })
            {
                (_pressAt, _pressed) = (e.GetPosition(TabList), tab);
                return;
            }
        }

        static DependencyObject? Parent(DependencyObject d) => d is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
    }

    private void OnCardDrag(object sender, MouseEventArgs e)
    {
        if (_pressAt is not { } start || _pressed is not { } tab || e.LeftButton != MouseButtonState.Pressed)
        {
            _pressAt = null;
            return;
        }
        var moved = e.GetPosition(TabList) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance * 2
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        _pressAt = null;
        var data = new DataObject(SessionFormat, JsonSerializer.Serialize(new DraggedSession(AppPaths.FamilyName, AppPaths.WorkspaceName, tab.Id, tab.Title)));
        var allowed = DragDropEffects.Copy | (MoveBlockReason(tab) is null ? DragDropEffects.Move : DragDropEffects.None);
        try { DragDrop.DoDragDrop(TabList, data, allowed); }
        catch (Exception ex) { Log.Write($"transfer: drag failed: {ex.Message}"); }
    }

    private static DraggedSession? Dragged(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(SessionFormat) || e.Data.GetData(SessionFormat) is not string json) return null;
        try { return JsonSerializer.Deserialize<DraggedSession>(json); }
        catch (JsonException) { return null; }
    }

    // Only from another workspace of this copy of Agmen; Ctrl copies, as in Explorer.
    private static DragDropEffects DropEffect(DragEventArgs e, DraggedSession? session)
    {
        if (session is null || session.Family != AppPaths.FamilyName
            || session.Workspace.Equals(AppPaths.WorkspaceName, StringComparison.OrdinalIgnoreCase)) return DragDropEffects.None;
        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 || (e.AllowedEffects & DragDropEffects.Move) == 0;
        return (copy ? DragDropEffects.Copy : DragDropEffects.Move) & e.AllowedEffects;
    }

    private void OnSessionDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DropEffect(e, Dragged(e));
        e.Handled = true;
    }

    private void OnSessionDrop(object sender, DragEventArgs e)
    {
        var session = Dragged(e);
        var effect = DropEffect(e, session);
        e.Effects = effect;
        e.Handled = true;
        if (session is null || effect == DragDropEffects.None) return;
        try
        {
            bool copy = effect == DragDropEffects.Copy;
            SessionTransfer.Post(SessionTransfer.Workspace(session.Workspace).DataDir,
                new(TransferNote.Send, AppPaths.WorkspaceName, Tab: session.Tab, To: AppPaths.WorkspaceName, Copy: copy));
            Notice($"{(copy ? "Copying" : "Moving")} '{session.Title}' here from {session.Workspace}…");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notice($"Couldn't bring '{session.Title}' here: {ex.Message}");
        }
    }
}
