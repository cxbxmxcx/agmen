using System.IO;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// What Codex 0.177 and later announce in a pseudoconsole: idle at its prompt, working once a
/// message went in, done or error when the turn ended, blocked while a command waited for approval,
/// and the questions it can start with, each under an id of its own.
/// </summary>
internal static class CodexStateChecks
{
    private static string Osc(string body, string end = "\x07") => "\x1b]7501;" + body + end;

    internal static void Run()
    {
        Expect("idle", Osc("state=idle:app=codex"));
        Expect("busy", "text" + Osc("state=working:app=codex") + "more");
        Expect("waiting", Osc("state=blocked:app=codex:kind=permission"));
        Expect("idle", Osc("state=done:app=codex", "\x1b\\"));
        Expect("idle", Osc("state=working:app=codex"), Osc("state=error:app=codex"));
        Expect(null, Osc("state=idle:app=codex"), Osc("state=clear"));
        Expect("waiting", Osc("state=working:app=codex") + "\x1b]0;title\x07" + Osc("state=blocked:app=codex:kind=permission"));
        Expect(null, "\x1b]0;[ ! ] Action Required | codex\x07");
        Expect("busy", Osc("state=working:app=codex"), Osc("state=thinking:app=codex"));
        Expect("idle", "\x1b]7501;" + new string('x', 400), Osc("state=idle:app=codex"));

        // A question Codex starts with comes and goes without a word about the session itself.
        Expect("waiting", Osc("state=blocked:app=codex:kind=permission:id=startup/trust"));
        Expect(null, Osc("state=blocked:app=codex:kind=permission:id=startup/trust"), Osc("state=clear:id=startup/trust"));
        Expect("waiting", Osc("state=idle:app=codex"), Osc("state=blocked:app=codex:kind=permission:id=startup/hooks"));
        Expect("idle", Osc("state=idle:app=codex"), Osc("state=blocked:app=codex:kind=permission:id=startup/hooks"), Osc("state=clear:id=startup/hooks"));

        foreach (var (output, asks) in new[]
                 {
                     (Osc("state=blocked:app=codex:kind=permission:id=startup/trust"), true), (Osc("state=blocked:app=codex:kind=permission:id=startup/hooks"), false),
                     (Osc("state=blocked:app=codex:kind=permission"), false), (Osc("state=blocked:id=startup/trust") + Osc("state=clear:id=startup/trust"), false)
                 })
        {
            var started = new CodexTerminalState();
            started.Read(output);
            if (started.AsksTrust != asks) throw new Exception($"Codex {(asks ? "asked" : "didn't ask")} about the folder, but Agmen read otherwise.");
        }

        // An announcement split between two pieces of output, anywhere along it.
        var whole = "abc" + Osc("state=blocked:app=codex:kind=permission") + "def";
        for (int cut = 1; cut < whole.Length; cut++) Expect("waiting", whole[..cut], whole[cut..]);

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
        // A question it started with is answered before its prompt is there.
        Status(monitor, tab, "waiting", "waiting");
        Status(monitor, tab, null, "idle");
        // Every agent's card names its branch, not only Claude Code's.
        var repo = Directory.CreateDirectory(Path.Combine(AppPaths.DataDir, "codex-branch")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/topic\n");
        var there = tab with { Cwd = repo };
        if (monitor.Poll(new[] { there })[there.Id].GitBranch != "topic") throw new Exception("A Codex tab in a repository showed no branch.");
        Console.WriteLine("Codex state checks passed.");
    }

    private static void Expect(string? status, params string[] output)
    {
        var state = new CodexTerminalState();
        foreach (var piece in output) state.Read(piece);
        if (state.Status != status)
            throw new Exception($"Codex output {string.Concat(output).Replace("\x1b", "ESC").Replace("\x07", "BEL")} read as {state.Status ?? "null"}, not {status ?? "null"}.");
    }

    private static void Status(AgentMonitor monitor, AgentTabRef tab, string? terminal, string expected)
    {
        var info = monitor.Poll(new[] { tab with { TerminalStatus = terminal } })[tab.Id];
        if (info.Status != expected)
            throw new Exception($"A Codex tab whose terminal said {terminal ?? "nothing"} showed {info.Status}, not {expected}.");
    }
}
