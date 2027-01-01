using System.IO;
using System.Text.Json.Nodes;
using Agmen.Services;

namespace Agmen.Agents;

/// <summary>
/// Agmen ran Kimi Code through 0.5.2, and its Connect step wrote to Kimi's global config. This
/// finds what is left of that and, when the user asks in the Connect agents window, removes
/// exactly it: the agmen tool server and the shared servers in mcp.json, the rule in config.toml
/// that let Agmen's tools run without asking, and the agmen agent.
/// </summary>
internal static class KimiCleanup
{
    private const string RecordKey = "kimi";
    private const string RuleTable = "[[permission.rules]]";
    private const string RuleComment = "# Added by Agmen's Connect, and removed by Disconnect: Agmen's own tools run without asking.";
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".kimi-code");

    internal static string McpFile => McpIn(Folder);
    private static string McpIn(string folder) => Path.Combine(folder, "mcp.json");
    private static string ConfigIn(string folder) => Path.Combine(folder, "config.toml");
    private static string AgentIn(string folder) => Path.Combine(folder, "agents", AgentGuide.AgentName + ".md");

    /// <summary>What is left, in words for the window; null when nothing is, or Kimi's config can't be read.</summary>
    public static string? Left() => Left(Folder);

    public static void Remove() => Remove(Folder, AgentConnect.SharedRecordFile);

    internal static string? Left(string folder)
    {
        try
        {
            var server = AgentConnect.Read(McpIn(folder))?["mcpServers"]?[AgentConnect.Key] as JsonObject;
            var left = new List<string>();
            if (server is not null) left.Add("Agmen's tool server in " + AgentConnect.Shown(McpIn(folder)));
            if (RuleIn(Lines(ConfigIn(folder))) is not null) left.Add("its permission rule in " + AgentConnect.Shown(ConfigIn(folder)));
            if (File.Exists(AgentIn(folder))) left.Add("its agent, " + AgentConnect.Shown(AgentIn(folder)));
            if (left.Count == 0) return null;
            var text = "Agmen no longer runs Kimi Code, but Kimi's config still has what Connect added in an earlier version: "
                       + string.Join(", ", left) + ".";
            return server is null || AgentConnect.UsesThisInstallation(server) ? text
                : text + $" It belongs to another copy of Agmen, {server["command"]}. Leave it if you still run Kimi Code there.";
        }
        catch (Exception ex)
        {
            Log.Write($"connect: couldn't look for Agmen's entries in Kimi Code's config: {ex.Message}");
            return null;
        }
    }

    internal static void Remove(string folder, string recordFile) => AgentConnect.EditConfig(() =>
    {
        var mcp = McpIn(folder);
        AgentConnect.UnshareServers(RecordKey, mcp, recordFile);
        if (AgentConnect.Read(mcp)?["mcpServers"]?[AgentConnect.Key] is not null)
            AgentConnect.Update(mcp, root => (root["mcpServers"] as JsonObject)?.Remove(AgentConnect.Key));
        RemoveRule(ConfigIn(folder));
        if (File.Exists(AgentIn(folder))) File.Delete(AgentIn(folder));
        Log.Write("connect: removed Agmen's entries from Kimi Code's config");
    });

    private static string[] Lines(string path) =>
        File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n").Split('\n') : [];

    /// <summary>
    /// The lines of Agmen's [[permission.rules]] table, from its comment to its last key, or null
    /// when it isn't there. A table counts only with exactly the two keys Agmen wrote.
    /// </summary>
    private static (int Start, int End)? RuleIn(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() != RuleTable) continue;
            var keys = new List<string>();
            int last = i;
            for (int j = i + 1; j < lines.Length && !lines[j].TrimStart().StartsWith('['); j++)
            {
                var line = lines[j].Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                keys.Add(line.Replace(" ", "").Replace('\'', '"'));
                last = j;
            }
            if (keys.Count == 2 && keys.Contains("decision=\"allow\"") && keys.Contains("pattern=\"mcp__agmen__*\""))
                return (i > 0 && lines[i - 1].Trim() == RuleComment ? i - 1 : i, last);
        }
        return null;
    }

    private static void RemoveRule(string path)
    {
        var lines = Lines(path).ToList();
        if (RuleIn(lines.ToArray()) is not { } range) return;
        lines.RemoveRange(range.Start, range.End - range.Start + 1);
        // The blank line Connect put before the rule goes with it.
        if (range.Start > 0 && lines[range.Start - 1].Trim().Length == 0
            && (range.Start == lines.Count || lines[range.Start].Trim().Length == 0))
            lines.RemoveAt(range.Start - 1);
        AgentConnect.BackUp(path);
        AgentConnect.WriteText(path, string.Join("\n", lines).TrimEnd('\n') + "\n");
    }
}
