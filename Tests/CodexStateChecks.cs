using System.IO;
using Agmen.Agents;
using Agmen.Hosting;

namespace Agmen.Tests;

/// <summary>
/// What Codex 0.177 announced in a pseudoconsole: idle at its prompt, working once a message went
/// in, done when the turn ended, blocked while a command waited for approval, and idle when Esc
/// stopped that turn.
/// </summary>
internal static class CodexStateChecks
{
    private static string Osc(string body, string end = "\x07") => "\x1b]7501;" + body + end;

    internal static void Run()
    {
        Expect(Osc("state=idle:app=codex"), "idle");
        Expect("text" + Osc("state=working:app=codex") + "more", "busy");
        Expect(Osc("state=blocked:app=codex:kind=permission"), "waiting");
        Expect(Osc("state=blocked:app=codex:kind=question:id=startup/update"), "waiting");
        Expect(Osc("state=done:app=codex", "\x1b\\"), "idle");
        Expect(Osc("state=clear"), "");
        Expect(Osc("state=working:app=codex") + "\x1b]0;title\x07" + Osc("state=blocked:app=codex:kind=permission"), "waiting");
        Expect("\x1b]0;[ ! ] Action Required | codex\x07", null);
        Expect(Osc("state=thinking:app=codex"), null);

        // An announcement split between two pieces of output, anywhere along it.
        var whole = "abc" + Osc("state=blocked:app=codex:kind=permission") + "def";
        for (int cut = 1; cut < whole.Length; cut++)
        {
            var first = CodexTerminalState.Read(whole[..cut], out var carry);
            var second = CodexTerminalState.Read(carry + whole[cut..], out var rest);
            if ((second ?? first) != "waiting" || rest.Length != 0)
                throw new Exception($"A Codex state cut after {cut} characters read as {second ?? first ?? "nothing"}.");
        }
        if (CodexTerminalState.Read("\x1b]7501;" + new string('x', 400), out var none) is not null || none.Length != 0)
            throw new Exception("An announcement that never ends was kept.");

        // The terminal's word is the tab's status, whatever the session file had.
        var monitor = new AgentMonitor();
        var tab = new AgentTabRef(Guid.NewGuid(), AgentKind.Codex, Path.GetTempPath(), Environment.ProcessId,
                                  DateTime.Now, Guid.NewGuid().ToString());
        Status(monitor, tab, null, "idle");
        Status(monitor, tab, "busy", "busy");
        Status(monitor, tab, "waiting", "waiting");
        // A turn-finished notification, then Codex says it is idle too.
        monitor.OnHook(tab, "notify", new System.Text.Json.Nodes.JsonObject { ["thread-id"] = tab.SessionId });
        Status(monitor, tab, "idle", "idle");
        Status(monitor, tab, "busy", "busy");
        Console.WriteLine("Codex state checks passed.");
    }

    private static void Expect(string output, string? status)
    {
        var got = CodexTerminalState.Read(output, out _);
        if (got != status)
            throw new Exception($"Codex output {output.Replace("\x1b", "ESC").Replace("\x07", "BEL")} read as {got ?? "null"}, not {status ?? "null"}.");
    }

    private static void Status(AgentMonitor monitor, AgentTabRef tab, string? terminal, string expected)
    {
        var info = monitor.Poll(new[] { tab with { TerminalStatus = terminal } })[tab.Id];
        if (info.Status != expected)
            throw new Exception($"A Codex tab whose terminal said {terminal ?? "nothing"} showed {info.Status}, not {expected}.");
    }
}
