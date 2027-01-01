using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Agmen.Inspect;
using Agmen.Orchestration;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// A tab that starts a new conversation, such as a fork, reads its session id from its own
/// process's registry file. Only a live process's own, complete record counts.
/// </summary>
internal static class RegistryLookupChecks
{
    internal static void Run()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agmen-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            int pid = Environment.ProcessId;
            long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            const string id = "3c3be6d5-a134-4441-b865-91b47fb2f71a";

            Check(SessionMonitor.RegisteredSessionId(pid, dir) is null, "a process that hasn't registered has no session");

            Write(pid, $$"""{"pid":{{pid}},"sessionId":"{{id}}","cwd":"C:\\x","startedAt":{{started}}}""");
            Check(SessionMonitor.RegisteredSessionId(pid, dir) == id, "a running process's own record gives its session");

            Write(pid, $$"""{"pid":{{pid}},"sessionId":"","startedAt":{{started}}}""");
            Check(SessionMonitor.RegisteredSessionId(pid, dir) is null, "a record without a session id gives none");

            Write(pid, $$"""{"pid":{{pid}},"sessionId":"{{id}}","startedAt":""");
            Check(SessionMonitor.RegisteredSessionId(pid, dir) is null, "a half-written record is skipped");

            Write(pid, $$"""{"pid":{{pid + 4}},"sessionId":"{{id}}","startedAt":{{started}}}""");
            Check(SessionMonitor.RegisteredSessionId(pid, dir) is null, "a record naming another process isn't this one's");

            // A record older than the process holding its pid belongs to an earlier process.
            long before = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeMilliseconds();
            var start = Process.GetCurrentProcess().StartTime.ToUniversalTime();
            if (start > DateTime.UtcNow.AddHours(-2).AddSeconds(30))
            {
                Write(pid, $$"""{"pid":{{pid}},"sessionId":"{{id}}","startedAt":{{before}}}""");
                Check(SessionMonitor.RegisteredSessionId(pid, dir) is null, "a reused pid's old record is ignored");
            }

            using var ended = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
            int gone = ended.Id;
            ended.WaitForExit();
            Write(gone, $$"""{"pid":{{gone}},"sessionId":"{{id}}","startedAt":{{started}}}""");
            Check(SessionMonitor.RegisteredSessionId(gone, dir) is null, "an ended process has no running session");

            Check(SessionMonitor.RegisteredSessionId(0, dir) is null, "a tab without a process has no session");
            MovedFolder(dir, id);
        }
        finally { Directory.Delete(dir, recursive: true); }

        void Write(int pid, string json) => File.WriteAllText(Path.Combine(dir, pid + ".json"), json);
    }

    /// <summary>A user can keep Claude Code's folder elsewhere, and everything in it moves along.</summary>
    private static void MovedFolder(string dir, string id)
    {
        var before = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", dir);
            int pid = Environment.ProcessId;
            string project = Path.Combine(dir, "project"), sessions = Path.Combine(dir, "sessions");
            string conversation = Path.Combine(dir, "projects", SessionInspection.ClaudeSlug(project), id + ".jsonl");
            foreach (var folder in new[] { sessions, Path.GetDirectoryName(conversation)! }) Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(sessions, pid + ".json"),
                $$"""{"pid":{{pid}},"sessionId":"{{id}}","startedAt":{{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}""");
            File.WriteAllText(conversation, "");
            File.WriteAllText(Path.Combine(dir, ".claude.json"),
                new JsonObject { ["projects"] = new JsonObject { [project] = new JsonObject { ["hasTrustDialogAccepted"] = true } } }.ToJsonString());
            Check(SessionMonitor.RegisteredSessionId(pid) == id && SessionMonitor.LiveSessionIds().SetEquals([id]), "sessions are read from a folder the user chose");
            Check(RestoreService.FindTranscriptPath(id, project) == conversation, "and so are conversations");
            Check(ClaudeConfig.IsTrusted(project), "and the folders the user trusts");
        }
        finally { Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", before); }
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Registry lookup check failed: {what}.");
    }
}
