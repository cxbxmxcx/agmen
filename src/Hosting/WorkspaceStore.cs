using System.IO;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Hosting;

/// <summary>
/// A tab as saved in workspace.json. <paramref name="Agent"/> is the agent's id; none means Claude
/// Code. <paramref name="ParentId"/> places it in the session tree, and <paramref name="Collapsed"/>
/// says whether its children are folded away. <paramref name="Model"/> and <paramref name="Effort"/>
/// are the session's own, such as a parent chose; none means the agent's settings.
/// <paramref name="FilesHiddenUpTo"/> is set once the user hid the files the session had sent by then.
/// <paramref name="FlowHost"/> and <paramref name="FlowNode"/> make it a step of that session's workflow.
/// <paramref name="WorksForParent"/> says its parent gave it its last work, so the parent follows up on it.
/// </summary>
public sealed record SavedTab(Guid Id, string Cwd, string? SessionId, string? Title, bool Ended, string? Category = null,
                             bool IsPrimary = false, string? Note = null, string? Agent = null,
                             Guid? ParentId = null, bool Collapsed = false, string? Model = null, string? Effort = null,
                             Guid? HandoffId = null, string? Role = null, DateTimeOffset? FilesHiddenUpTo = null,
                             Guid? FlowHost = null, string? FlowNode = null, bool WorksForParent = false);
public sealed record SavedBounds(double Left, double Top, double Width, double Height, bool Maximized);
public sealed record NativeHandoff(Guid HistoryId, Guid? ParentId);

/// <summary>Everything the workspace needs to come back after a restart or a crash.</summary>
public sealed class WorkspaceState
{
    public List<SavedTab> Tabs { get; set; } = new();
    public Guid? Selected { get; set; }
    public SavedBounds? Bounds { get; set; }
    public string? LastFolder { get; set; }
    /// <summary>The agent last picked for a new session, which Ctrl+Shift+T starts again.</summary>
    public string? LastAgent { get; set; }
    public bool Notifications { get; set; } = true;
    /// <summary>
    /// A Claude Code primary's conversation, so closing its tab and starting it again picks up
    /// where it was. Kept for workspaces saved before any agent could be the primary.
    /// </summary>
    public string? PrimarySessionId { get; set; }
    /// <summary>The agent the primary runs as, by id; none means Claude Code.</summary>
    public string? PrimaryAgent { get; set; }
    /// <summary>Each agent's own primary conversation, by agent id, so switching back to an agent resumes it.</summary>
    public Dictionary<string, string>? PrimarySessions { get; set; }
    public Dictionary<string, Guid>? PrimaryHandoffs { get; set; }
    public Dictionary<string, NativeHandoff>? NativeHandoffs { get; set; }
    /// <summary>The id of the plugin this workspace runs, if any.</summary>
    public string? Plugin { get; set; }
    /// <summary>The plugin workflow's latest run.</summary>
    public Agmen.Plugins.WorkflowRun? Workflow { get; set; }
    /// <summary>The workflows sessions hold, by the tab's id.</summary>
    public Dictionary<Guid, Agmen.Flows.FlowState>? Flows { get; set; }
    /// <summary>With a session and its workflow both shown: side by side rather than one above the other, and the workflow's share.</summary>
    public bool? FlowBeside { get; set; }
    /// <summary>Whether sessions keep a working memory unless one says otherwise. Steps of workflows don't.</summary>
    public bool? MemoryForAll { get; set; }
    public double? FlowShare { get; set; }

    internal void RememberNativeHandoff(HostedTab tab)
    {
        if (tab.SessionId is not { Length: > 0 } id || tab.HandoffId is not { } history) return;
        (NativeHandoffs ??= new())[NativeKey(tab.Agent, id)] = new NativeHandoff(history, tab.ParentId);
    }

    internal Guid? HandoffForNative(AgentKind agent, string? sessionId, HostedTab? caller)
    {
        if (sessionId is null || NativeHandoffs is null || !NativeHandoffs.TryGetValue(NativeKey(agent, sessionId), out var saved)
            || saved == null)
            return null;
        if (caller is not null && !caller.IsPrimary && saved.ParentId != caller.Id)
            throw new InvalidOperationException("Only the original parent can reopen this child's inherited conversation. The user can reopen it from History.");
        return saved.HistoryId;
    }

    private static string NativeKey(AgentKind agent, string id) => AgentProfiles.Id(agent) + ":" + id.ToLowerInvariant();
}

public static class WorkspaceStore
{
    private static string FilePath => AppPaths.PathOf("workspace.json");

    /// <summary>True when this copy of Agmen has never saved a workspace: the first time it runs.</summary>
    public static bool FirstRun { get; private set; }

    public static WorkspaceState Load()
    {
        FirstRun = !File.Exists(FilePath);
        return SafeFile.Load<WorkspaceState>(FilePath) ?? new();
    }

    /// <summary>Returns whether the workspace was saved.</summary>
    public static bool Save(WorkspaceState state)
    {
        try
        {
            SafeFile.Save(FilePath, state, backup: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"workspace save failed: {ex.Message}");
            return false;
        }
    }
}
