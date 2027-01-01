using System.IO;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Moving and copying sessions between workspaces: the mailbox, the owner record and the inherited conversation.</summary>
internal static class TransferChecks
{
    internal static void Run()
    {
        var root = Path.Combine(AppPaths.DataDir, "transfer-check");
        Directory.CreateDirectory(root);

        // The owner record passes to the other workspace, which may then resume the conversation.
        var owners = Path.Combine(root, "owners");
        var research = new WorkspaceSessions(owners, "Research", false);
        var writing = new WorkspaceSessions(owners, "Writing", false);
        var id = Guid.NewGuid().ToString();
        research.Claim(AgentKind.Claude, id);
        research.Give(AgentKind.Claude, id, "Writing");
        Expect(writing.Visible(AgentKind.Claude, id) && !research.Visible(AgentKind.Claude, id), "a moved conversation still belongs to its old workspace");
        writing.Claim(AgentKind.Claude, id);
        try { research.Give(AgentKind.Claude, id, "Research"); throw new Exception("A workspace gave away a conversation it doesn't own."); }
        catch (InvalidOperationException) { }

        // A move that fails leaves every conversation with the workspace that has the sessions.
        string kept = Guid.NewGuid().ToString(), others = Guid.NewGuid().ToString();
        research.Claim(AgentKind.Codex, kept);
        writing.Claim(AgentKind.Claude, others);
        SavedTab Saved(string agent, string session) => new(Guid.NewGuid(), root, session, "moving", false, Agent: agent);
        var notAFolder = Path.Combine(root, "not-a-folder");
        File.WriteAllText(notAFolder, "");
        foreach (var (moving, to) in new[] { (new List<SavedTab> { Saved("codex", kept), Saved("claude", others) }, root), ([Saved("codex", kept)], notAFolder) })
        {
            try { SessionTransfer.HandOver(new(TransferNote.Arrive, "Research", moving), research, writing, to); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Expect(research.Visible(AgentKind.Codex, kept) && !writing.Visible(AgentKind.Codex, kept), "a failed move gave a conversation away");
                Expect(SessionTransfer.Waiting(root).Count == 0, "a failed move left a note");
                continue;
            }
            throw new Exception("A move that can't work reported nothing.");
        }
        var moved = Path.Combine(root, "moved");
        SessionTransfer.HandOver(new(TransferNote.Arrive, "Research", [Saved("codex", kept), new(Guid.NewGuid(), root, null, "new", false)]), research, writing, moved);
        Expect(writing.Visible(AgentKind.Codex, kept) && SessionTransfer.Waiting(moved) is [{ Note.Tabs.Count: 2 }], "a move didn't pass its conversations on");

        // A damaged owner record names nobody, so the conversation can be opened again.
        foreach (var damaged in new[] { "", new string('\0', 8) })
        {
            File.WriteAllText(Directory.GetFiles(Path.Combine(owners, "session-owners")).Single(f => File.ReadAllText(f) == "Writing" && IsOwnerOf(f, kept)), damaged);
            Expect(research.OtherOwner(AgentKind.Codex, kept) is null, "a damaged owner record kept its conversation");
            writing.Claim(AgentKind.Codex, kept);
            Expect(writing.Visible(AgentKind.Codex, kept), "a conversation couldn't be claimed again");
        }

        // Notes arrive whole and in order, and wait until they are done with.
        var mail = Path.Combine(root, "target");
        var parent = new SavedTab(Guid.NewGuid(), root, "s-1", "builder", false, ParentId: Guid.NewGuid(), Agent: "codex");
        var child = new SavedTab(Guid.NewGuid(), root, "s-2", "step", false, ParentId: parent.Id);
        var branch = SessionTransfer.Branch([parent, child]);
        Expect(branch[0].ParentId is null && branch[1].ParentId == parent.Id, "a moved branch must keep its shape and lose its old parent");
        SessionTransfer.Post(mail, new(TransferNote.Arrive, "Research", branch));
        SessionTransfer.Post(mail, new(TransferNote.Send, "Writing", Tab: child.Id, To: "Writing", Copy: true));
        File.WriteAllText(Path.Combine(SessionTransfer.Mailbox(mail), "0-damaged.json"), "{ \"Kind\": ");
        SessionTransfer.Post(mail, new(TransferNote.Open, "Writing", Requests: OpenRequest.Parse(["--open-agent", "codex", "here"])));
        var waiting = SessionTransfer.Waiting(mail);
        var notes = waiting.Select(w => w.Note).ToList();
        Expect(notes.Count == 3 && notes[2].Requests is [{ Agent: "codex" }] && notes[0].Kind == TransferNote.Arrive && notes[1].Kind == TransferNote.Send, "notes came out of order");
        Expect(notes[0].Tabs is [{ Agent: "codex", SessionId: "s-1" }, { Title: "step" }] && notes[1].Copy && notes[1].Tab == child.Id, "a note lost what it carried");
        File.Delete(waiting[1].File);
        Expect(SessionTransfer.Waiting(mail).Select(w => w.File).SequenceEqual([waiting[0].File, waiting[2].File]), "a note didn't wait until it was done with");
        Expect(File.Exists(Path.Combine(SessionTransfer.Mailbox(mail), "0-damaged.json.bad")), "a damaged note wasn't put aside");

        // A copy starts fresh with the conversation, and takes it along to the other workspace.
        var native = Path.Combine(root, "native.jsonl");
        File.WriteAllText(native, "{\"type\":\"user\",\"message\":{\"content\":\"first turn\"}}\n");
        var first = ConversationHistory.Capture(null, AgentKind.Claude, native);
        File.AppendAllText(native, "{\"type\":\"user\",\"message\":{\"content\":\"second turn\"}}\n");
        var second = ConversationHistory.Capture(first, AgentKind.Claude, native) ?? throw new Exception("No capture.");
        var copy = SessionTransfer.Duplicate(parent with { Ended = true, IsPrimary = true }, second);
        Expect(copy.Id != parent.Id && copy.SessionId is null && copy.HandoffId == second && !copy.Ended && !copy.IsPrimary && copy.ParentId is null,
            "a copy must be a new session that inherits the conversation");
        SessionTransfer.CopyHistory(second, mail);
        var copied = Directory.GetFiles(Path.Combine(mail, "conversation-history")).Select(Path.GetFileName).ToHashSet();
        Expect(copied.SetEquals(ConversationHistory.FilesOf(second).Select(Path.GetFileName)) && copied.Count == 2,
            "a copied conversation must take the earlier ones it continues");
    }

    private static bool IsOwnerOf(string record, string id) => Path.GetFileNameWithoutExtension(record) == Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("codex/" + id)));

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
