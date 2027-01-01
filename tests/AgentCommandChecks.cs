using System.IO;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>An agent is found however it was installed: by its own installer, npm or pnpm, in the order of PATH.</summary>
internal static class AgentCommandChecks
{
    internal static void Run()
    {
        var root = Path.Combine(AppPaths.DataDir, "agent-commands");
        string Folder(string name) => Path.Combine(root, name);
        string Put(string path, string text = "")
        {
            path = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        var native = Put(@"native\codex.exe");
        var npmScript = Put(@"npm\node_modules\@openai\codex\bin\codex.js");
        var npmNode = Put(@"npm\node.exe");
        Put(@"npm\codex.cmd", "@ECHO off\r\nIF EXIST \"%dp0%\\node.exe\" (\r\n  SET \"_prog=%dp0%\\node.exe\"\r\n) ELSE (\r\n  SET \"_prog=node\"\r\n)\r\n"
            + "endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & \"%_prog%\"  \"%dp0%\\node_modules\\@openai\\codex\\bin\\codex.js\" %*\r\n");
        var npmClaude = Put(@"npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe");
        Put(@"npm\claude.cmd", "@ECHO off\r\nCALL :find_dp0\r\n\"%dp0%\\node_modules\\@anthropic-ai\\claude-code\\bin\\claude.exe\"   %*\r\n");
        var pnpmScript = Put(@"pnpm\global\5\node_modules\@openai\codex\bin\codex.js");
        Put(@"pnpm\codex.cmd", "@IF EXIST \"%~dp0\\node.exe\" (\r\n  \"%~dp0\\node.exe\"  \"%~dp0\\global\\5\\node_modules\\@openai\\codex\\bin\\codex.js\" %*\r\n)");
        Put(@"other\codex.cmd", "@other-launcher run codex %*");
        Put(@"empty\readme.txt");

        void Finds(AgentKind agent, AgentCommand? wanted, params string[] folders)
        {
            var found = AgentCommand.Find(agent, folders.Select(Folder));
            if (found != wanted) throw new InvalidOperationException($"{agent} in {string.Join(", ", folders)}: found {found}, not {wanted}.");
        }
        Finds(AgentKind.Codex, new(native), "empty", "missing", "native", "npm");
        Finds(AgentKind.Codex, new(npmNode, npmScript), "npm", "native");
        Finds(AgentKind.Codex, new(native), "other", "native");
        Finds(AgentKind.Claude, new(npmClaude), "native", "npm");
        Finds(AgentKind.Antigravity, null, "native", "npm", "pnpm", "other", "empty");
        // pnpm keeps no node of its own beside the command, so this one needs node on PATH.
        if (LoginEnvironment.PathFolders().Select(f => Path.Combine(f, "node.exe")).FirstOrDefault(File.Exists) is { } node)
            Finds(AgentKind.Codex, new(node, pnpmScript), "pnpm");

        var curl = new AgentCommand(Path.Combine(Environment.SystemDirectory, "curl.exe"));
        if (!curl.Has("--data") || curl.Has("--dat") || curl.Has("--no-daemon") || new AgentCommand(native).Has("--data"))
            throw new InvalidOperationException("The options of a program weren't read from its --help.");

        // A key in a server's address or arguments, and what the user asked, stay out of the log.
        var line = string.Join(' ', new[]
        {
            @"C:\my agents\codex.exe", "-c", "mcp_servers.agmen.args=['--mcp']", "-c", @"mcp_servers.tool.command='C:\my tools\t.exe'", "-c", "mcp_servers.tool.args=['--key','a \"b\" KEY']",
            "-c", "mcp_servers.web-search.url='https://example.com/mcp?key=KEY'", "-c", "developer_instructions=\"" + new string('x', 300) + "\"", "--", "What is the KEY?\nTell me."
        }.Select(HostedTab.QuoteArg));
        var logged = AgentCommand.ForLog(line, withPrompt: true);
        if (logged.Contains("KEY") || !logged.StartsWith(@"""C:\my agents\codex.exe"" -c mcp_servers.agmen.args=['--mcp'] -c ""mcp_servers.tool.command='C:\my tools\t.exe'"" -c ""mcp_servers.tool.args=… -c mcp_servers.web-search.url=… -c ")
            || !logged.EndsWith("x… -- …") || logged.Length > 330 || AgentCommand.ForLog("claude.exe --resume 1", withPrompt: false) != "claude.exe --resume 1")
            throw new InvalidOperationException($"The log has more of a command line than it should: {logged}");

        if (SharedServers.Toml(@"C:\Users\O'Brien\Agmen.exe") != @"""C:\\Users\\O\u0027Brien\\Agmen.exe""" || SharedServers.Toml(@"C:\Agmen\Agmen.exe") != @"'C:\Agmen\Agmen.exe'")
            throw new InvalidOperationException("A path with an apostrophe isn't a TOML string.");
    }
}
