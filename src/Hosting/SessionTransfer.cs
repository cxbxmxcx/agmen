using System.IO;
using System.Text.Json;
using Agmen.Agents;
using Agmen.Flows;
using Agmen.Services;

namespace Agmen.Hosting;

/// <summary>
/// A note one workspace leaves in another's mailbox. <c>arrive</c> brings sessions in, as they were
/// saved, with the workflows they hold. <c>send</c> asks the workspace that has <see cref="Tab"/> to
/// move it, or copy it when <see cref="Copy"/> is set, to <see cref="To"/>: a session dropped on
/// another workspace's window. <c>open</c> comes from a second start of this workspace, and holds
/// the sessions its command line asks for.
/// </summary>
public sealed record TransferNote(string Kind, string From, List<SavedTab>? Tabs = null,
                                  Dictionary<Guid, FlowState>? Flows = null, Guid? Tab = null, string? To = null, bool Copy = false,
                                  List<OpenRequest>? Requests = null)
{
    public const string Arrive = "arrive", Send = "send", Open = "open";
}

/// <summary>
/// Moves sessions between the workspaces of one family. Each workspace runs in its own process with
/// its own data folder; a note in the other's mailbox folder carries what it needs, and the record
/// of which workspace owns a conversation passes with it.
/// </summary>
internal static class SessionTransfer
{
    private const string MailboxName = "mailbox";

    internal static string Mailbox(string dataDir) => Path.Combine(dataDir, MailboxName);

    /// <summary>Leave a note for another workspace, all at once so it never reads half of one.</summary>
    internal static void Post(string dataDir, TransferNote note) =>
        SafeFile.Save(Path.Combine(Mailbox(dataDir), $"{DateTime.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}.json"), note);

    /// <summary>
    /// Pass the conversations of a note's sessions to another workspace and leave it the note. When
    /// that fails they stay with this one, as nobody else knows of them.
    /// </summary>
    internal static void HandOver(TransferNote note, WorkspaceSessions from, WorkspaceSessions to, string toDataDir)
    {
        var given = new List<(AgentKind Agent, string Id)>();
        try
        {
            foreach (var tab in note.Tabs ?? [])
            {
                if (tab.SessionId is not { } id || AgentProfiles.OfSaved(tab.Agent) is not { } agent) continue;
                from.Give(agent, id, to.Name);
                given.Add((agent, id));
            }
            Post(toDataDir, note);
        }
        catch
        {
            foreach (var (agent, id) in given) to.Give(agent, id, from.Name);
            throw;
        }
    }

    /// <summary>The notes waiting in this workspace's mailbox, oldest first. Each waits until its file is deleted.</summary>
    internal static List<(string File, TransferNote Note)> Waiting(string dataDir)
    {
        var notes = new List<(string, TransferNote)>();
        var folder = Mailbox(dataDir);
        if (!Directory.Exists(folder)) return notes;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            try { notes.Add((file, JsonSerializer.Deserialize<TransferNote>(File.ReadAllText(file)) ?? throw new JsonException("it's empty"))); }
            catch (IOException) { /* held by a scanner: next time */ }
            catch (JsonException ex) { PutAside(file, ex); }
        }
        return notes;
    }

    /// <summary>Keep a note that can't be followed, out of the way of the others.</summary>
    internal static void PutAside(string file, Exception problem)
    {
        Log.Write($"transfer: can't follow the note {Path.GetFileName(file)}: {problem.Message}");
        try { File.Move(file, file + ".bad", overwrite: true); } catch (IOException) { /* next time */ }
    }

    /// <summary>
    /// Copy a saved conversation, with the earlier ones it continues, to another workspace's data
    /// folder. A session that inherited a conversation reads it from its own workspace.
    /// </summary>
    internal static void CopyHistory(Guid? history, string toDataDir)
    {
        if (history is not { } id) return;
        var target = Path.Combine(toDataDir, "conversation-history");
        Directory.CreateDirectory(target);
        foreach (var file in ConversationHistory.FilesOf(id))
        {
            var copy = Path.Combine(target, Path.GetFileName(file));
            if (File.Exists(copy)) continue;
            File.Copy(file, copy + ".tmp", overwrite: true);
            File.Move(copy + ".tmp", copy, overwrite: true);
        }
    }

    /// <summary>The sessions of one branch, as the target saves them: the top one without a parent.</summary>
    internal static List<SavedTab> Branch(IReadOnlyList<SavedTab> tabs) =>
        tabs.Select((t, i) => i == 0 ? t with { ParentId = null } : t).ToList();

    /// <summary>A copy of one session that starts fresh and inherits the conversation <paramref name="history"/>.</summary>
    internal static SavedTab Duplicate(SavedTab source, Guid history) =>
        source with { Id = Guid.NewGuid(), SessionId = null, Ended = false, ParentId = null, HandoffId = history,
                      IsPrimary = false, FlowHost = null, FlowNode = null, FilesHiddenUpTo = null };

    internal static WorkspaceIdentity Workspace(string name) => new(AppPaths.FamilyName, name);
}
