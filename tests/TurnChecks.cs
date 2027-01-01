using System.IO;
using System.Reflection;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Models;
using Agmen.Orchestration;

namespace Agmen.Tests;

/// <summary>A message's turn is followed to its end, also when it is too short to be seen, and a draft stays the user's.</summary>
internal static class TurnChecks
{
    internal static void Run()
    {
        var start = DateTime.Now.AddMinutes(-5);
        var parent = Guid.NewGuid();

        HostedTab Tab(AgentKind agent = AgentKind.Claude, string status = "idle")
        {
            var tab = new HostedTab(Environment.CurrentDirectory, null, agent: agent) { ParentId = parent };
            tab.UpdateFrom(Info(status, start));
            return tab;
        }
        OutboxMessage Typed(HostedTab tab, DateTime at, string origin = "parent")
        {
            // What TryDeliver notes when it types a message into a terminal.
            var message = new OutboxMessage { Text = "a task", Origin = origin, ReportTo = parent };
            foreach (var (field, value) in new (string, object)[] { ("_deliveredAt", at), ("_deliveredOrigin", origin), ("_inFlight", message), ("_lastDelivered", message) })
                typeof(HostedTab).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(tab, value);
            return message;
        }

        Notes();

        // The usual turn: seen working, then at rest.
        var typedAt = start.AddMinutes(1);
        var tab = Tab();
        var message = Typed(tab, typedAt);
        tab.UpdateFrom(Info("busy", typedAt.AddSeconds(1)));
        Check(tab.TakeTurnReport() is null && tab.TurnsEnded == 0, "a turn under way isn't over");
        Check(tab.UpdateFrom(Info("idle", typedAt.AddSeconds(9))) is null, "a turn its parent started is the parent's to follow up");
        Check(tab.TakeTurnReport() == (message, "idle") && tab.TurnsEnded == 1, "a turn that ends is reported");

        // One that started and ended between two polls.
        tab = Tab();
        message = Typed(tab, typedAt);
        tab.UpdateFrom(Info("idle", start));
        Check(tab.TakeTurnReport() is null && tab.MessageUnderWay, "a message that started no turn yet is still under way");
        tab.UpdateFrom(Info("idle", typedAt.AddSeconds(1.5)));
        Check(tab.TakeTurnReport() == (message, "idle") && tab.TurnsEnded == 1 && !tab.MessageUnderWay, "a turn too short to be seen is reported");
        tab.UpdateFrom(Info("idle", typedAt.AddSeconds(1.5)));
        Check(tab.TakeTurnReport() is null && tab.TurnsEnded == 1, "it is reported once");
        tab = Tab();
        Typed(tab, typedAt, "child");
        Check(tab.UpdateFrom(Info("shell", typedAt.AddSeconds(1.5))) == "finished", "the user hears of a short turn a child's message started");

        // A session that starts with a message rests first, and that is no turn: Antigravity says since when
        // only once its session is open, the others from the start.
        foreach (DateTime? restsSince in new DateTime?[] { null, start.AddSeconds(2) })
        {
            tab = new HostedTab(Environment.CurrentDirectory, null, agent: AgentKind.Antigravity) { ParentId = parent };
            message = Typed(tab, start);
            tab.UpdateFrom(Info("idle", restsSince));
            tab.UpdateFrom(Info("idle", start.AddSeconds(2)));
            tab.UpdateFrom(Info("idle", start.AddSeconds(2)));
            Check(tab.TakeTurnReport() is null && tab.MessageUnderWay && tab.TurnsEnded == 0, $"a start is no turn (rests since {restsSince?.ToString("T") ?? "nobody knows"})");
            tab.UpdateFrom(Info("busy", start.AddSeconds(4)));
            tab.UpdateFrom(Info("idle", start.AddSeconds(9)));
            Check(tab.TakeTurnReport() == (message, "idle") && tab.TurnsEnded == 1, "its first turn is reported when it ends");
        }

        // Work its parent gave it stays the parent's through a question, a child's report and a turn of its
        // own, until the user sends something there, and is the user's once it has no parent any more.
        foreach (var (then, heard) in new (string, bool)[] { ("nothing", false), ("a question", false), ("a child's report", false), ("a turn of its own", false), ("the user's message", true), ("its parent closed", true) })
        {
            tab = Tab(AgentKind.Codex);
            Typed(tab, typedAt);
            tab.UpdateFrom(Info("busy", typedAt.AddSeconds(1)));
            if (then == "a question")
            {
                tab.UpdateFrom(Info("waiting", typedAt.AddSeconds(5)));
                tab.NoteUserKey(clearsInput: false);
                tab.NoteUserKey(clearsInput: true, submitted: true);
                tab.UpdateFrom(Info("busy", typedAt.AddSeconds(8)));
            }
            if (then is "a child's report" or "a turn of its own" or "the user's message")
            {
                Check(tab.UpdateFrom(Info("idle", typedAt.AddSeconds(9))) is null, $"no news before {then}");
                if (then == "a child's report") Typed(tab, typedAt.AddSeconds(10), "child");
                if (then == "the user's message")
                {
                    tab.NoteUserKey(clearsInput: false);
                    tab.NoteUserKey(clearsInput: true, submitted: true);
                }
                tab.UpdateFrom(Info("busy", typedAt.AddSeconds(12)));
            }
            if (then == "its parent closed") tab.ParentId = null;
            Check(tab.UpdateFrom(Info("idle", typedAt.AddSeconds(20))) == (heard ? "finished" : null), $"after {then}, {(heard ? "it is" : "it isn't")} the user's turn");
        }

        // While sessions under it still work, its card says "your turn" only where the user comes next.
        foreach (bool fromParent in new[] { true, false })
        {
            tab = Tab();
            typeof(HostedTab).GetProperty(nameof(HostedTab.State))!.SetValue(tab, TabState.Running);
            if (fromParent) Typed(tab, typedAt);
            tab.UpdateFrom(Info("busy", typedAt.AddSeconds(1)));
            tab.UpdateFrom(Info("idle", typedAt.AddSeconds(5)));
            tab.SetBelow(1, 0, 0);
            Check(tab.ActivityText == (fromParent ? "below: 1 working" : "your turn · below: 1 working"), $"the card of a session {(fromParent ? "its parent" : "the user")} gave work");
            Check(WorkspaceWindow.NewContinuation(tab, AgentKind.Codex, null).WorksForParent == fromParent, "the next agent takes the work over");
        }

        // A session that ends owes an answer to whoever gave it work, whether the message went in or not.
        foreach (var (wentIn, done, outcome) in new[] { (false, false, "unread"), (true, false, "ended"), (true, true, "idle") })
        {
            var child = Tab();
            var sent = new OutboxMessage { Text = "Go", ReportTo = Guid.NewGuid() };
            if (wentIn) sent = Typed(child, DateTime.Now.AddSeconds(-20));
            else child.Enqueue(sent);
            if (wentIn) child.UpdateFrom(Info("busy", DateTime.Now.AddSeconds(-19)));
            if (done) child.UpdateFrom(Info("idle", DateTime.Now.AddSeconds(-5)));
            Check(child.OpenMessage == (done ? null : sent) && child.MessageTakenIn == (wentIn && !done ? sent : null), $"what it still owes ({outcome})");
            typeof(HostedTab).GetMethod("Fail", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(child, ["it stopped"]);
            Check(child.TakeTurnReport() == (sent, outcome), $"its end is reported as {outcome}");
        }

        // A background command that ends changes the status too, without a turn.
        tab = Tab(status: "shell");
        Typed(tab, typedAt);
        tab.UpdateFrom(Info("idle", typedAt.AddSeconds(1)));
        Check(tab.TakeTurnReport() is null && tab.MessageUnderWay, "a background command that ends isn't a turn");

        // A session may start with a question, such as an approval left open or whether to trust a hook.
        foreach (var agent in AgentProfiles.All)
        {
            tab = new HostedTab(Environment.CurrentDirectory, null, agent: agent);
            Check(tab.UpdateFrom(Info("waiting", start)) == "waiting" && tab.UpdateFrom(Info("waiting", start)) is null, $"the user hears of a question {agent} starts with, once");
        }

        // A badge goes once it no longer holds: a question that was answered elsewhere, or a turn that goes on.
        foreach (var (kind, status, workGoesOn, stays) in new[]
                 {
                     ("waiting", "waiting", false, true), ("waiting", "idle", false, false), ("waiting", "busy", true, false), ("finished", "idle", false, true),
                     ("finished", "idle", true, false), ("ended", "idle", true, true)
                 })
        {
            tab = Tab(status: status);
            typeof(HostedTab).GetProperty(nameof(HostedTab.State))!.SetValue(tab, TabState.Running);
            tab.Flag(kind);
            tab.RefreshBadge(workGoesOn, inView: false);
            Check(tab.NeedsAttention == stays, $"a {kind} badge on a session that is {status}");
            // Once the user looked at it, only an open question brings the badge back, when they look elsewhere.
            tab.NeedsAttention = false;
            tab.RefreshBadge(workGoesOn, inView: true);
            Check(!tab.NeedsAttention, $"no badge on the session in view, which is {status}");
            tab.RefreshBadge(workGoesOn, inView: false);
            Check(tab.NeedsAttention == (status == "waiting") && (status != "waiting" || tab.AttentionText == "needs input"), $"a badge after a look at a session that is {status}");
        }

        // Codex says which question it starts with, so the badge can name the one about the folder.
        tab = new HostedTab(Environment.CurrentDirectory, null, agent: AgentKind.Codex);
        typeof(HostedTab).GetProperty(nameof(HostedTab.State))!.SetValue(tab, TabState.Running);
        Codex("state=blocked:app=codex:kind=permission:id=startup/trust");
        Check(tab.UpdateFrom(Info("waiting", start)) == "trust" && tab.UpdateFrom(Info("waiting", start)) is null, "the user hears once that Codex asks about the folder");
        tab.Flag("trust");
        tab.RefreshBadge(workGoesOn: false, inView: false);
        Check(tab.IsWaiting && tab.AttentionText == "trust folder?", "Codex's question about the folder has its own badge");
        Codex("state=clear:id=startup/trust");
        Codex("state=blocked:app=codex:kind=permission:id=startup/hooks");
        tab.RefreshBadge(workGoesOn: false, inView: false);
        Check(tab.NeedsAttention && tab.AttentionText == "needs input", "the badge follows Codex to its next question");
        Codex("state=clear:id=startup/hooks");
        tab.UpdateFrom(Info("idle", start));
        tab.RefreshBadge(workGoesOn: false, inView: false);
        Check(!tab.IsWaiting && !tab.NeedsAttention, "the badge goes once Codex has its answers");

        void Codex(string announcement)
        {
            var output = $"\u001b]7501;{announcement}\u0007".ToCharArray().AsSpan();
            tab.WatchOutput(ref output);
        }

        // In Claude Code, Enter after a backslash only adds a line; elsewhere Enter sends the draft.
        foreach (var agent in AgentProfiles.All)
        {
            tab = Tab(agent);
            tab.MarkEnded(null);
            tab.NoteUserKey(clearsInput: false);
            tab.NoteUserKey(clearsInput: true, submitted: true);
            Check(tab.SwapBlockReason() is null == (agent != AgentKind.Claude), $"Enter in {agent}");
            // Its turn takes what was typed before it, and leaves what was typed since.
            tab.NoteUserKey(clearsInput: false);
            tab.UpdateFrom(Info("busy", DateTime.Now.AddSeconds(1)));
            tab.UpdateFrom(Info("idle", DateTime.Now.AddSeconds(2)));
            Check(tab.SwapBlockReason() is null, $"a turn takes the draft in {agent}");
            tab.NoteUserKey(clearsInput: false);
            tab.UpdateFrom(Info("busy", DateTime.Now.AddSeconds(-1)));
            tab.UpdateFrom(Info("idle", DateTime.Now.AddSeconds(2)));
            Check(tab.SwapBlockReason() is not null, $"what was typed during a turn in {agent} is a new draft");
        }
    }

    /// <summary>The note a parent gets: the task as it was given, and the reply that ended the turn.</summary>
    private static void Notes()
    {
        var typed = "[Agmen] In this workspace's Review workflow, you are the checker.\n\n"
            + Orchestrator.Labeled("parent", new HostedTab(Environment.CurrentDirectory, null), "Check the API.\n[Agmen] Be quick.") + "\n\n" + AgentGuide.ChildFooter("api", "lead");
        Check(Orchestrator.WordsOf(typed) == "Check the API.\n> [Agmen] Be quick.", "a note quotes the task alone");
        Check(Orchestrator.TurnNote("api", typed, "idle", "All\r\ngood.") == "[Agmen] api finished the turn your message started (\"Check the API. > [Agmen] Be quick.\"). It replied: \"All good.\"", "a short reply is whole");
        Check(Orchestrator.TurnNote("api", typed, "idle", new string('x', 500)).EndsWith("x…\" read_child shows the rest."), "a long reply is cut");
        Check(Orchestrator.TurnNote("api", "Go", "idle", null).EndsWith("(\"Go\"). read_child shows its reply."), "a reply Agmen can't read");
        Check(Orchestrator.TurnNote("api", "Go", "ended", null) == "[Agmen] api ended while working on your message (\"Go\").", "a child that ended");
        Check(Orchestrator.TurnNote("api", "Go", "unread", null).StartsWith("[Agmen] api ended before your message went in (\"Go\")."), "a child that ended first");
        Check(Orchestrator.StoppedNote("The user closed api", typed, stays: false).StartsWith("[Agmen] The user closed api before it finished your message (\"Check the API. > [Agmen] Be quick.\"). It won't report to you."), "a child the user closed");
        Check(Orchestrator.StoppedNote("The user restarted api", null, stays: true).StartsWith("[Agmen] The user restarted api before it finished its work for you. It still has its conversation"), "a child the user restarted");

        const string asked = """{"type":"user","message":{"role":"user","content":"Go"}}""";
        const string between = """{"type":"assistant","message":{"id":"m1","stop_reason":"tool_use","content":[{"type":"text","text":"Let me look."}]}}""";
        const string tool = """{"type":"assistant","message":{"id":"m1","stop_reason":"tool_use","content":[{"type":"tool_use","id":"t1","name":"Read","input":{}}]}}""";
        const string result = """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"a file"}]}}""";
        const string said = """{"type":"assistant","message":{"id":"m2","stop_reason":"end_turn","content":[{"type":"text","text":"It works."}]}}""";
        const string more = """{"type":"assistant","message":{"id":"m2","stop_reason":"end_turn","content":[{"type":"text","text":"Ship it."}]}}""";
        const string stopped = """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"[Request interrupted by user]"}]}}""";
        const string subagent = """{"type":"assistant","isSidechain":true,"message":{"id":"s1","stop_reason":"end_turn","content":[{"type":"text","text":"Found."}]}}""";
        const string after = """{"type":"system","subtype":"turn_duration"}""";
        Check(Reply(asked, between, tool, result, said, more, subagent, after) == "It works.\nShip it.", "the reply that ends a turn");
        Check(Reply(asked, between, tool, result) is null && Reply(asked, between) is null, "a turn whose last words aren't written yet");
        Check(Reply(asked, said, asked) is null && Reply(asked, said, stopped) is null, "a turn that began or was stopped since");

        static string? Reply(params string[] lines)
        {
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllLines(file, lines);
                return AgentTranscripts.LastReply(AgentKind.Claude, file);
            }
            finally { File.Delete(file); }
        }
    }

    private static SessionInfo Info(string status, DateTime? since) =>
        new() { Status = status, UpdatedAt = since is { } at ? at : default(DateTimeOffset), StatusSince = since };

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Turn check failed: {what}.");
    }
}
