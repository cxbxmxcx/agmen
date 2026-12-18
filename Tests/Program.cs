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
        try
        {
            WorkspaceSessionChecks.Run();
            NamedWorkspaceChecks.Run();
            TransferChecks.Run();
            MemoryChecks.Run();
            InspectChecks.Run();
            PersistenceChecks.Run();
            HistoryChecks.Run();
            HistoryTreeChecks.Run();
            LinkChecks.Run();
            UpdateChecks.Run();
            TranscriptUsageChecks.Run();
            SentFileChecks.Run();
            RestoreLookupChecks.Run();
            RegistryLookupChecks.Run();
            PromptInputChecks.Run();
            PluginChecks.Run();
            FlowChecks.Run();
            WorkspaceChecks.Run();
            SharingChecks.Run();
            IdentityChecks.Run();
            AntigravityHookChecks.Run();
            SessionActivityChecks.Run();
            WorkspaceRoutingChecks.Run();
            CodexIdentityChecks.Run();
            CodexStateChecks.Run();
            if (args.Contains("--native"))
            {
                RedirectedTerminalChecks.Run();
                RedirectedTerminalChecks.RunCodexState();
                NativeConversationChecks.Run();
                UpdateChecks.RunScript();
            }
            if (args.Contains("--real-providers")) RealProviderTerminalChecks.Run();
            Console.WriteLine("Conversation checks passed.");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}
