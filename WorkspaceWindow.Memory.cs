using Agmen.Hosting;
using Agmen.Memory;
using Agmen.Services;

namespace Agmen;

/// <summary>
/// Working memory: after each turn of a session that keeps one, an observer updates its notes, and
/// when the session's context passes its budget it starts over from them.
/// </summary>
public partial class WorkspaceWindow
{
    internal const string StartOverPrompt = "[Agmen] Agmen started this session over to keep its context small. The conversation so far is saved. "
        + "First call get_working_memory: it says what you were doing, what was decided and why, what was ruled out, and what was learned. "
        + "To find a detail it leaves out, use search_handoff and then read_handoff at a match's offset; don't read the whole conversation. "
        + "Then say in two or three lines where things stand and what comes next, and wait for the user or your parent.";

    // The turns each tab had when the observer last looked: per tab object, as a new one counts from zero.
    private readonly Dictionary<HostedTab, int> _memoryTurns = new();
    private readonly HashSet<Guid> _observing = new();
    private static readonly SemaphoreSlim Observers = new(2);

    /// <summary>Whether this session keeps a working memory: its own choice, or the workspace's for sessions that aren't workflow steps.</summary>
    internal bool KeepsMemory(HostedTab tab, MemoryState? state = null) =>
        (state ?? WorkingMemory.State(tab.Id)).On ?? (_state.MemoryForAll == true && tab.FlowNode is null);

    internal bool MemoryForAll
    {
        get => _state.MemoryForAll == true;
        set { _state.MemoryForAll = value; RequestSave(); }
    }

    internal HostedTab? TabById(Guid id) => _tabs.FirstOrDefault(t => t.Id == id);

    private void MemoryTick()
    {
        foreach (var gone in _memoryTurns.Keys.Where(t => !_tabs.Contains(t)).ToList()) _memoryTurns.Remove(gone);
        foreach (var tab in _tabs.ToList())
        {
            if (!_memoryTurns.TryGetValue(tab, out int seen))
            {
                _memoryTurns[tab] = tab.TurnsEnded;
                continue;
            }
            if (tab.TurnsEnded <= seen || _observing.Contains(tab.Id) || !tab.AtRestFor(TimeSpan.FromSeconds(3)) || tab.MessageUnderWay) continue;
            _memoryTurns[tab] = tab.TurnsEnded;
            if (KeepsMemory(tab)) _ = ObserveAsync(tab);
        }
    }

    /// <summary>Have the observer read what the session added since it last looked, and update the notes.</summary>
    internal async Task ObserveAsync(HostedTab tab)
    {
        var id = tab.Id;
        if (!_observing.Add(id)) return;
        try
        {
            var path = HandoffTranscript(tab);
            if (path is null) return;
            var (agent, title, cwd) = (tab.Agent, tab.Title, tab.Cwd);
            var before = WorkingMemory.State(id);
            int read = string.Equals(before.Transcript, path, StringComparison.OrdinalIgnoreCase) ? before.Read : 0;
            await Observers.WaitAsync();
            try
            {
                var portable = await Task.Run(() => WorkingMemory.Portable(agent, path));
                var unread = WorkingMemory.Unread(portable, read);
                if (unread.Trim().Length < 40) return;
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));
                MemoryNotes had, notes;
                do
                {
                    had = WorkingMemory.Notes(id);
                    notes = await WorkingMemory.ObserveAsync(id, WorkingMemory.Request(had, unread, title, cwd), limit.Token);
                }
                while (WorkingMemory.Notes(id) != had);   // the user changed them meanwhile: go on from theirs
                WorkingMemory.Save(id, notes);
                // The window may have changed the settings meanwhile: keep those.
                var state = WorkingMemory.State(id);
                if (!string.Equals(state.Transcript, path, StringComparison.OrdinalIgnoreCase) || state.Fixed is null)
                    state.Fixed = TabById(id)?.Session?.Info.ContextTokens is > 0 and var context
                        ? WorkingMemory.FixedPart(context, portable.Length) : null;
                (state.Transcript, state.Read, state.Updated, state.Problem) = (path, portable.Length, DateTimeOffset.Now, null);
                state.Updates++;
                WorkingMemory.Save(id, state);
                Log.Write($"memory: {title} noted {unread.Length:N0} new characters");
            }
            finally { Observers.Release(); }
            MemoryChanged?.Invoke(id);
            if (TabById(id) is { } now) await StartOverIfFullAsync(now);
        }
        catch (Exception ex)
        {
            var state = WorkingMemory.State(id);
            state.Problem = ex.Message;
            WorkingMemory.Save(id, state);
            Log.Write($"memory: {tab.Title} not noted: {ex.Message}");
            MemoryChanged?.Invoke(id);
        }
        finally { _observing.Remove(id); }
    }

    /// <summary>The working memory of a session changed: its window shows it again.</summary>
    internal event Action<Guid>? MemoryChanged;

    private async Task StartOverIfFullAsync(HostedTab tab)
    {
        var state = WorkingMemory.State(tab.Id);
        long used = WorkingMemory.Used(tab.Session?.Info.ContextTokens ?? 0, state);
        if (used <= state.Budget || WorkingMemory.Notes(tab.Id).Working.Trim().Length == 0) return;
        // A step's session belongs to its run, and one that holds a running workflow to that run.
        if (tab.FlowHost is { } host && FlowOf(host)?.Run is { Open: true } || FlowOf(tab.Id)?.Run is { Open: true }) return;
        if (state.Refreshed is { } last && DateTimeOffset.Now - last < TimeSpan.FromMinutes(10)) return;
        if (tab.SwapBlockReason() is not null) return;   // the user is typing, or it's busy: after the next turn
        await StartOverAsync(tab, $"its conversation reached {used / 1000:N0}k tokens, over its budget of {state.Budget / 1000:N0}k");
    }

    /// <summary>Start the session over in a new conversation of the same agent, from its working memory.</summary>
    internal async Task StartOverAsync(HostedTab tab, string why)
    {
        try
        {
            Log.Write($"memory: starting {tab.Title} over: {why}");
            await SwapAsync(tab, tab.Agent, StartOverPrompt);
            var state = WorkingMemory.State(tab.Id);
            (state.Refreshed, state.Refreshes) = (DateTimeOffset.Now, state.Refreshes + 1);
            WorkingMemory.Save(tab.Id, state);
            MemoryChanged?.Invoke(tab.Id);
        }
        catch (Exception ex) { Notice($"Couldn't start '{tab.Title}' over: {ex.Message}"); }
    }

    internal void ShowMemory(HostedTab tab)
    {
        var window = new MemoryWindow(this, tab.Id) { Owner = IsVisible ? this : null };
        window.Show();
    }
}
