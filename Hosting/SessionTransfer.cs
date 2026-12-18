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
/// another workspace's window.
/// </summary>
public sealed record TransferNote(string Kind, string From, List<SavedTab>? Tabs = null,
                                  Dictionary<Guid, FlowState>? Flows = null, Guid? Tab = null, string? To = null, bool Copy = false)
{
    public const string Arrive = "arrive", Send = "send";
}

/// <summary>
/// Moves sessions between the workspaces of one family. Each workspace runs in its own process with
/// its own data folder; a note in the other's mailbox folder carries what it needs, and the record
/// of which workspace owns a conversation passes with it.
/// </summary>
internal static class SessionTransfer
{
    private const string MailboxName = "mailbox";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static string Mailbox(string dataDir) => Path.Combine(dataDir, MailboxName);

    /// <summary>Leave a note for another workspace, all at once so it never reads half of one.</summary>
    internal static void Post(string dataDir, TransferNote note)
    {
        var folder = Mailbox(dataDir);
        Directory.CreateDirectory(folder);
        var name = $"{DateTime.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}";
        var temporary = Path.Combine(folder, name + ".tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(note, Options));
        File.Move(temporary, Path.Combine(folder, name + ".json"));
    }

    /// <summary>The notes waiting in this workspace's mailbox, oldest first. Each is taken out as it's read.</summary>
    internal static List<TransferNote> Take(string dataDir)
    {
        var notes = new List<TransferNote>();
        var folder = Mailbox(dataDir);
        if (!Directory.Exists(folder)) return notes;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var note = JsonSerializer.Deserialize<TransferNote>(File.ReadAllText(file));
                File.Delete(file);
                if (note is not null) notes.Add(note);
            }
            catch (IOException) { /* still being written or held by a scanner: next time */ }
            catch (JsonException ex)
            {
                Log.Write($"transfer: unreadable note {Path.GetFileName(file)}: {ex.Message}");
                try { File.Move(file, file + ".bad", overwrite: true); } catch (IOException) { }
            }
        }
        return notes;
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
            if (!File.Exists(copy)) File.Copy(file, copy);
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
