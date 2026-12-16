using System.IO;
using System.Text.RegularExpressions;
using Agmen.Agents;

namespace Agmen.Flows;

/// <summary>
/// A step's tool settings as each agent's command line. Claude Code and Codex enforce them. Kimi
/// Code and Antigravity have no switch for one session, so there they are only instructions,
/// except for starting sessions, which Agmen itself refuses.
/// </summary>
internal static class FlowLimits
{
    /// <summary>What the settings come down to for an agent, for the inspector.</summary>
    internal static string Explain(AgentKind agent, FlowTools tools)
    {
        var name = AgentProfiles.DisplayName(agent);
        if (agent is not (AgentKind.Claude or AgentKind.Codex))
            return $"{name} has no switch for these in one session: it is told them, but nothing stops it. Only starting Agmen sessions is enforced.";
        var text = new List<string> { $"{name} enforces these." };
        if (agent == AgentKind.Codex && !tools.Commands) text.Add("It reads files with commands, so without them it only knows what it is handed.");
        if (agent == AgentKind.Codex && !tools.Edit && tools.Commands) text.Add("It runs in its read-only sandbox, commands included.");
        if (agent == AgentKind.Claude && !tools.Edit && tools.Commands) text.Add("But a command it runs could still change files: turn commands off too for a strict reader.");
        if (!(tools.Edit && tools.Commands && tools.Web) && tools.Servers is not { Count: 0 })
            text.Add("An MCP server brings tools of its own, and some can run code or reach the web. Choose Only Agmen's to rule that out.");
        if (agent == AgentKind.Claude && tools.Servers is { Count: > 0 }) text.Add("Servers from Claude Code's plugins and claude.ai connectors stay on too.");
        return string.Join(" ", text);
    }

    internal static string InWords(FlowTools t)
    {
        var no = new List<string>();
        if (!t.Edit) no.Add("- Don't create, change or delete files.");
        if (!t.Commands) no.Add("- Don't run commands.");
        if (!t.Web) no.Add("- Don't use the web.");
        if (!t.Children) no.Add("- Don't start other sessions or subagents.");
        if (t.Servers is { Count: 0 }) no.Add("- Don't use MCP servers other than agmen.");
        else if (t.Servers is { } some) no.Add($"- Use only these MCP servers besides agmen: {string.Join(", ", some)}.");
        return string.Join("\n", no);
    }

    /// <summary>Claude Code's arguments. The list is one value, so the flag can't swallow the arguments after it.</summary>
    internal static IEnumerable<string> Claude(FlowTools t)
    {
        var deny = new List<string>();
        if (!t.Edit) deny.AddRange(["Edit", "Write", "NotebookEdit"]);
        if (!t.Commands) deny.AddRange(["Bash", "PowerShell", "Monitor"]);
        if (!t.Web) deny.AddRange(["WebFetch", "WebSearch"]);
        if (!t.Children) deny.AddRange(["Agent", "Task", "Workflow", "mcp__agmen__spawn_child"]);
        if (t.Servers is { Count: > 0 } some)
            deny.AddRange(SharedServers.Load().Where(s => !some.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                .Select(s => "mcp__" + Regex.Replace(s.RawName, "[^A-Za-z0-9_-]", "_")));
        if (deny.Count > 0)
        {
            yield return "--disallowedTools";
            yield return string.Join(",", deny);
        }
        if (t.Servers is { Count: 0 }) yield return "--strict-mcp-config";   // only the config Agmen passes: its own server
    }

    /// <summary>Codex's launch arguments with the step's limits: editing off means its read-only sandbox.</summary>
    internal static IEnumerable<string> Codex(AgentLaunch launch, FlowTools t)
    {
        foreach (var arg in AgentSettings.CodexArgs(t.Edit ? launch : launch with { Permissions = null })) yield return arg;
        if (!t.Edit)
        {
            yield return "-a";
            yield return launch.Permissions is "never" or "full-access" ? "never" : "on-request";
            yield return "-s";
            yield return "read-only";
        }
        if (!t.Commands)
            foreach (var feature in new[] { "shell_tool", "unified_exec" })
            {
                yield return "--disable";
                yield return feature;
            }
        if (!t.Web)
        {
            yield return "-c";
            yield return "web_search='disabled'";
        }
        if (!t.Children)
        {
            yield return "--disable";
            yield return "multi_agent";
            // Newer models have subagent tools that the feature switch leaves in place.
            yield return "-c";
            yield return "agents.enabled=false";
        }
        // Codex's plugins and apps bring servers that config.toml doesn't list.
        if (t.Servers is not null)
            foreach (var feature in new[] { "plugins", "apps" })
            {
                yield return "--disable";
                yield return feature;
            }
        if (t.Servers is { } some)
            foreach (var name in CodexServers().Where(s => s != "agmen" && !some.Contains(s, StringComparer.OrdinalIgnoreCase)))
            {
                yield return "-c";
                yield return $"mcp_servers.{name}.enabled=false";
            }
    }

    /// <summary>The servers Agmen would add for Codex, only those the step may use.</summary>
    internal static IEnumerable<string> CodexShared(FlowTools t) => t.Servers is not { } some ? SharedServers.CodexOverrides()
        : SharedServers.CodexOverrides(s => some.Contains(s.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>The servers in Codex's own config.toml whose names can go on a command line.</summary>
    internal static List<string> CodexServers()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml");
            if (!File.Exists(file)) return [];
            return File.ReadLines(file).Select(l => Regex.Match(l.Trim(), @"^\[mcp_servers\.([A-Za-z0-9_-]+)\]$"))
                .Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The MCP servers to choose from for an agent.</summary>
    internal static List<string> Choices(AgentKind agent) => SharedServers.Load().Select(s => s.Name)
        .Concat(agent == AgentKind.Codex ? CodexServers() : []).Where(s => s != "agmen")
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
}
