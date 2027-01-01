using System.IO;
using System.Text.Json.Nodes;
using Agmen.Agents;
using Agmen.Plugins;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Kimi Code, which Agmen ran through 0.5.2: saved sessions and plugins may still name it, and its
/// config may still hold what Connect wrote there. The cleanup removes exactly that.
/// </summary>
internal static class RetiredAgentChecks
{
    internal static void Run()
    {
        Check(AgentProfiles.OfSaved(null) == AgentKind.Claude && AgentProfiles.OfSaved("codex") == AgentKind.Codex,
            "a saved session names its agent, and none means Claude Code");
        Check(AgentProfiles.OfSaved("kimi") is null && AgentProfiles.Retired("kimi") == "Kimi Code" && AgentProfiles.Retired("cluade") is null,
            "a saved Kimi Code session isn't another agent's");
        Plugin();
        Cleanup();
    }

    private static void Plugin()
    {
        var root = Directory.CreateDirectory(AppPaths.PathOf("retired-plugin")).FullName;
        WorkspacePlugin Load(string agents)
        {
            File.WriteAllText(Path.Combine(root, WorkspacePlugin.ManifestName), $$"""
                { "schema": 1, "id": "old", "name": "Old", "roles": [ { "id": "builder", "agents": {{agents}} } ],
                  "workflow": { "stages": [ { "id": "build", "role": "builder" } ] } }
                """);
            return WorkspacePlugin.Load(root);
        }
        Check(Load("""["kimi", "claude"]""").Roles.Single().Agents.SequenceEqual([AgentKind.Claude]), "a plugin that also suits Kimi Code still loads");
        try { Load("""["cluade"]"""); }
        catch (PluginError e) when (e.Message.Contains("cluade")) { return; }
        throw new Exception("Retired agent check failed: a misspelled agent in a plugin was let through.");
    }

    private static void Cleanup()
    {
        var folder = Directory.CreateDirectory(AppPaths.PathOf("kimi-code")).FullName;
        string mcp = Path.Combine(folder, "mcp.json"), config = Path.Combine(folder, "config.toml"),
               agent = Path.Combine(folder, "agents", "agmen.md"), record = Path.Combine(folder, "shared-servers.json");
        Check(KimiCleanup.Left(folder) is null, "nothing is left where Connect never ran");

        // As Connect in 0.5.2 left it, beside the user's own servers, rules and agents.
        var shared = new JsonObject { ["url"] = "https://example.com/mcp" };
        File.WriteAllText(mcp, new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["mine"] = new JsonObject { ["command"] = "mine.exe" },
                ["agmen"] = ToolServer.Entry(),
                ["docs"] = shared.DeepClone(),
                ["edited"] = new JsonObject { ["url"] = "https://example.com/changed-by-the-user" },
            },
        }.ToJsonString());
        File.WriteAllText(record, new JsonObject
        {
            ["kimi"] = new JsonObject { ["added"] = new JsonObject { ["docs"] = shared.DeepClone(), ["edited"] = shared.DeepClone() }, ["declined"] = new JsonArray() },
            ["antigravity"] = new JsonObject { ["added"] = new JsonObject { ["docs"] = shared.DeepClone() } },
        }.ToJsonString());
        const string own = "default_model = \"k3\"\n\n[[permission.rules]]\ndecision = \"deny\"\npattern = \"Shell(rm *)\"\n";
        var before = own + "\n# Added by Agmen's Connect, and removed by Disconnect: Agmen's own tools run without asking.\n"
                     + "[[permission.rules]]\ndecision = \"allow\"\npattern = \"mcp__agmen__*\"\n";
        File.WriteAllText(config, before);
        Directory.CreateDirectory(Path.GetDirectoryName(agent)!);
        File.WriteAllText(agent, "---\nname: agmen\n---\n");
        File.WriteAllText(Path.Combine(folder, "agents", "mine.md"), "mine");

        var left = KimiCleanup.Left(folder);
        Check(left is not null && left.Contains("mcp.json") && left.Contains("config.toml") && left.Contains("agmen.md") && !left.Contains("another copy"),
            "the window says what Connect left in Kimi's config");
        KimiCleanup.Remove(folder, record);
        Check(KimiCleanup.Left(folder) is null, "nothing of Agmen's is left after the cleanup");
        var servers = JsonNode.Parse(File.ReadAllText(mcp))!["mcpServers"]!.AsObject();
        Check(servers.Select(s => s.Key).SequenceEqual(["mine", "edited"]), "the cleanup keeps the user's servers, and a shared one they changed");
        Check(File.ReadAllText(config) == own, "the cleanup removes only Agmen's rule from config.toml");
        Check(File.ReadAllText(config + ".agmen-backup") == before, "the cleanup keeps config.toml as it was before");
        Check(!File.Exists(agent) && File.Exists(Path.Combine(folder, "agents", "mine.md")), "the cleanup removes only Agmen's agent");
        var records = JsonNode.Parse(File.ReadAllText(record))!.AsObject();
        Check(!records.ContainsKey("kimi") && records.ContainsKey("antigravity"), "the cleanup forgets only Kimi's shared servers");

        // A registration that another copy of Agmen wrote is pointed out, since that copy may still use it.
        File.WriteAllText(mcp, """{ "mcpServers": { "agmen": { "command": "C:\\Other\\Agmen.exe", "args": ["--mcp"] } } }""");
        Check(KimiCleanup.Left(folder)?.Contains(@"C:\Other\Agmen.exe") == true, "another copy's registration is named");
        File.WriteAllText(mcp, "{ broken");
        Check(KimiCleanup.Left(folder) is null, "a config that can't be read is left alone");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Retired agent check failed: {what}.");
    }
}
