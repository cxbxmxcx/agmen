using System.IO;
using Agmen.Services;

namespace Agmen.Tests;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--mcp", ..] or ["--hook", ..])
        {
            Environment.ExitCode = Agmen.Program.Main(args);
            return;
        }
        if (args is ["--real-provider-workspace", var name, var report])
        {
            RealProviderTerminalChecks.RunWorkspace(name, report);
            return;
        }
        if (args is ["--terminal-stdio-host", var marker]) { RedirectedTerminalChecks.RunHost(marker); return; }
        if (args is ["--terminal-stdio-child", var result])
        {
            File.WriteAllText(result + ".tmp", $"{Console.IsInputRedirected},{Console.IsOutputRedirected},{Console.IsErrorRedirected}");
            File.Move(result + ".tmp", result);
            return;
        }
        if (args is ["--codex-state-host", var stateMarker]) { RedirectedTerminalChecks.RunCodexStateHost(stateMarker); return; }
        if (args is ["--codex-state-child", var stateFile]) { RedirectedTerminalChecks.RunCodexStateChild(stateFile); return; }
        if (args is ["--routing-host", var helper]) { WorkspaceRoutingChecks.RunHost(helper); return; }
        if (args is ["--inspect", var agentName, var transcript, var folder]) { InspectChecks.Print(agentName, transcript, folder); return; }
        string instance = "Agmen-tests-" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("AGMEN_INSTANCE", instance);
        string scratch = AppPaths.DataDir;
        if (Path.GetFileName(scratch) != instance) throw new InvalidOperationException("Expected an isolated test instance.");
        Directory.CreateDirectory(scratch);
        // Workflows are put away in the app, but their checks still run.
        Agmen.Flows.FlowFeature.Enabled = true;
        // --only names the groups to run, such as --only inspect,transfer. Without it, all run but the last two kinds.
        int at = Array.IndexOf(args, "--only");
        var only = at >= 0 && at + 1 < args.Length ? args[at + 1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : null;
        (string Name, string? Needs, Action Run)[] checks =
        [
            ("sessions", null, WorkspaceSessionChecks.Run),
            ("workspaces", null, NamedWorkspaceChecks.Run),
            ("transfer", null, TransferChecks.Run),
            ("memory", null, MemoryChecks.Run),
            ("inspect", null, InspectChecks.Run),
            ("commands", null, AgentCommandChecks.Run),
            ("persistence", null, PersistenceChecks.Run),
            ("history", null, HistoryChecks.Run),
            ("history-tree", null, HistoryTreeChecks.Run),
            ("links", null, LinkChecks.Run),
            ("update", null, UpdateChecks.Run),
            ("usage", null, TranscriptUsageChecks.Run),
            ("files", null, SentFileChecks.Run),
            ("restore-lookup", null, RestoreLookupChecks.Run),
            ("registry", null, RegistryLookupChecks.Run),
            ("prompt-input", null, PromptInputChecks.Run),
            ("git", null, GitChecks.Run),
            ("times", null, TimeChecks.Run),
            ("plugins", null, PluginChecks.Run),
            ("flows", null, FlowChecks.Run),
            ("tabs", null, WorkspaceChecks.Run),
            ("sharing", null, SharingChecks.Run),
            ("tool-server", null, ToolServerChecks.Run),
            ("identity", null, IdentityChecks.Run),
            ("antigravity-hooks", null, AntigravityHookChecks.Run),
            ("activity", null, SessionActivityChecks.Run),
            ("turns", null, TurnChecks.Run),
            ("routing", null, WorkspaceRoutingChecks.Run),
            ("codex-identity", null, CodexIdentityChecks.Run),
            ("codex-state", null, CodexStateChecks.Run),
            ("retired-agents", null, RetiredAgentChecks.Run),
            ("terminal", "--native", RedirectedTerminalChecks.Run),
            ("terminal-codex", "--native", RedirectedTerminalChecks.RunCodexState),
            ("terminal-readers", "--native", TerminalReaderChecks.Run),
            ("conversations", "--native", NativeConversationChecks.Run),
            ("update-script", "--native", UpdateChecks.RunScript),
            ("providers", "--real-providers", RealProviderTerminalChecks.Run),
        ];
        if (only?.FirstOrDefault(name => checks.All(c => c.Name != name)) is { } unknown)
            throw new ArgumentException($"There is no group '{unknown}'. Groups: {string.Join(", ", checks.Select(c => c.Name))}.");
        try
        {
            foreach (var check in checks)
                if (only?.Contains(check.Name) ?? (check.Needs is null || args.Contains(check.Needs))) check.Run();
            Console.WriteLine("Conversation checks passed.");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}
