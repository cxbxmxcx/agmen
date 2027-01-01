using System.Reflection;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Models;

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
            var tab = new HostedTab(Environment.CurrentDirectory, null, agent: agent);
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

    private static SessionInfo Info(string status, DateTime since) => new() { Status = status, UpdatedAt = since, StatusSince = since };

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Turn check failed: {what}.");
    }
}
