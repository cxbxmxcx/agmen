using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Agmen.Services;

namespace Agmen.Agents;

/// <summary>What starts an agent: its own program, or node and the script it runs.</summary>
public sealed record AgentCommand(string Program, string? Script = null)
{
    /// <summary>A folder searched before PATH, where the tests put an agent of their own.</summary>
    internal static string? TestFolder { get; set; }

    /// <summary>
    /// The command a terminal would run for this agent, or null when it isn't installed: the first
    /// one in the folders on PATH, or else the one where the agent's own installer puts it.
    /// </summary>
    public static AgentCommand? Find(AgentKind agent)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installer = agent switch
        {
            AgentKind.Codex => Path.Combine(local, "Programs", "OpenAI", "Codex", "bin"),
            AgentKind.Antigravity => Path.Combine(local, "agy", "bin"),
            _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        };
        var folders = LoginEnvironment.PathFolders().Append(installer);
        return Find(agent, TestFolder is { } test ? folders.Prepend(test) : folders);
    }

    private static readonly Regex Argument = new(@"(?:[^\s""]|""(?:\\.|[^""\\])*"")+", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex OtherServer = new(@"^""?mcp_servers\.(?!agmen\.)[\w-]+\.(?!command=)\w+=", RegexOptions.Compiled);

    /// <summary>
    /// An agent's command line as the log has it: long texts are cut, and the prompt is left out. So
    /// are the addresses and arguments of the user's other servers, which can hold keys.
    /// </summary>
    internal static string ForLog(string commandLine, bool withPrompt)
    {
        var args = Argument.Matches(commandLine).Select(m => m.Value).ToList();
        if (withPrompt) args[^1] = "…";
        return string.Join(' ', args.Select(a => OtherServer.Match(a) is { Success: true } server ? server.Value + "…" : a.Length > 200 ? a[..60] + "…" : a));
    }

    internal static AgentCommand? Find(AgentKind agent, IEnumerable<string> folders)
    {
        var name = agent switch { AgentKind.Codex => "codex", AgentKind.Antigravity => "agy", _ => "claude" };
        foreach (var folder in folders)
        {
            var program = Path.Combine(folder, name + ".exe");
            if (File.Exists(program)) return new AgentCommand(program);
            if (Wrapped(Path.Combine(folder, name + ".cmd")) is { } command) return command;
        }
        return null;
    }

    private static readonly Regex Target = new(@"""%(?:~dp0|dp0%)\\?([^""%]+\.(?:exe|js))""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// What the .cmd that npm or pnpm writes for a package runs: the package's program, or node on
    /// its script. It is started directly, because cmd.exe would read the quotes and percent signs
    /// of a first message again.
    /// </summary>
    private static AgentCommand? Wrapped(string wrapper)
    {
        if (!File.Exists(wrapper)) return null;
        var folder = Path.GetDirectoryName(wrapper)!;
        try
        {
            foreach (Match match in Target.Matches(File.ReadAllText(wrapper)))
            {
                var target = Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value));
                if (Path.GetFileName(target).Equals("node.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) continue;
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return new AgentCommand(target);
                var node = LoginEnvironment.PathFolders().Prepend(folder).Select(f => Path.Combine(f, "node.exe")).FirstOrDefault(File.Exists);
                return node is null ? null : new AgentCommand(node, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"couldn't read {wrapper}: {ex.Message}"); }
        return null;
    }

    private static readonly Dictionary<(string File, DateTime Changed), string> Help = new();

    /// <summary>Whether this version has an option, by its own --help: an agent stops at an option it doesn't know.</summary>
    public bool Has(string option)
    {
        var file = Script ?? Program;
        var version = (file, File.GetLastWriteTimeUtc(file));
        if (!Help.TryGetValue(version, out var help))
        {
            try
            {
                var start = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                if (Script is not null) start.ArgumentList.Add(Script);
                start.ArgumentList.Add("--help");
                using var probe = Process.Start(start)!;
                var output = probe.StandardOutput.ReadToEndAsync();
                if (!output.Wait(TimeSpan.FromSeconds(10)))
                {
                    probe.Kill(entireProcessTree: true);
                    throw new TimeoutException("--help took more than 10 seconds");
                }
                help = Help[version] = output.Result;
            }
            catch (Exception ex)
            {
                Log.Write($"couldn't read the options of {file}: {ex.Message}");   // and ask again next time
                return false;
            }
        }
        return Regex.IsMatch(help, $@"(?<![\w-]){Regex.Escape(option)}(?![\w-])");
    }
}
