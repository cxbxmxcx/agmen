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

        // Notes arrive whole, in order, and once.
        var mail = Path.Combine(root, "target");
        var parent = new SavedTab(Guid.NewGuid(), root, "s-1", "builder", false, ParentId: Guid.NewGuid(), Agent: "codex");
        var child = new SavedTab(Guid.NewGuid(), root, "s-2", "step", false, ParentId: parent.Id);
        var branch = SessionTransfer.Branch([parent, child]);
        Expect(branch[0].ParentId is null && branch[1].ParentId == parent.Id, "a moved branch must keep its shape and lose its old parent");
        SessionTransfer.Post(mail, new(TransferNote.Arrive, "Research", branch));
        SessionTransfer.Post(mail, new(TransferNote.Send, "Writing", Tab: child.Id, To: "Writing", Copy: true));
        var notes = SessionTransfer.Take(mail);
        Expect(notes.Count == 2 && notes[0].Kind == TransferNote.Arrive && notes[1].Kind == TransferNote.Send, "notes came out of order");
        Expect(notes[0].Tabs is [{ Agent: "codex", SessionId: "s-1" }, { Title: "step" }] && notes[1].Copy && notes[1].Tab == child.Id, "a note lost what it carried");
        Expect(SessionTransfer.Take(mail).Count == 0, "a note was read twice");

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

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
