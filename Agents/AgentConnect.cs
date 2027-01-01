using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agmen.Services;

namespace Agmen.Agents;

/// <summary>
/// The one-time Connect step for Antigravity, which reads Agmen's settings only from its global
/// config: the agmen tool server in ~/.gemini/config/mcp_config.json, its status hooks in
/// ~/.gemini/config/hooks.json, a permission in its settings.json that lets Agmen's own tools run
/// without asking, and an agmen agent carrying <see cref="AgentGuide"/>, which Agmen starts its
/// sessions with, since it takes no instructions on its command line. Connect also gives its MCP
/// config the servers every session shares (<see cref="SharedServers"/>), and Agmen keeps those in
/// step before each session starts. The user runs Connect from the Connect agents window, which
/// shows <see cref="Preview"/> first. <see cref="Disconnect"/> removes exactly what Connect added.
/// Before Agmen first changes a file, it keeps a copy beside it as *.agmen-backup.
/// </summary>
public static class AgentConnect
{
    public enum State { NotInstalled, NotConnected, Connected, ConnectedElsewhere, Unreadable, RegistrationRemaining, Incomplete }

    /// <summary>The name of Agmen's entries in an agent's config.</summary>
    internal const string Key = "agmen";
    private static readonly string[] AntigravityEvents = { "SessionStart", "PreInvocation", "PostInvocation", "Stop" };
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static string McpFile => Path.Combine(Home, ".gemini", "config", "mcp_config.json");
    private static string HooksFile => Path.Combine(Home, ".gemini", "config", "hooks.json");
    private static string SettingsFile => Path.Combine(Home, ".gemini", "antigravity-cli", "settings.json");
    /// <summary>Antigravity finds agents of the user's own in a folder per agent.</summary>
    private static string AgentFile => Path.Combine(Home, ".gemini", "config", "agents", AgentGuide.AgentName, "agent.md");

    /// <summary>Antigravity's permission grant that lets every Agmen tool run without asking.</summary>
    private const string AntigravityGrant = "mcp(agmen/*)";

    public static State Current => RegistrationState(AgentProfiles.IsInstalled(AgentKind.Antigravity), McpFile, HasProviderSetup);

    /// <summary>Whether the agent gets Agmen's tools only through Connect and isn't connected to this copy, so its sessions would have none.</summary>
    public static bool NeededFor(AgentKind agent) => agent == AgentKind.Antigravity && Current != State.Connected;

    internal static State RegistrationState(bool installed, string mcpFile, Func<bool, bool> hasProviderSetup)
    {
        try
        {
            var server = Read(mcpFile)?["mcpServers"]?[Key] as JsonObject;
            if (server == null) return installed ? State.NotConnected : State.NotInstalled;
            bool here = UsesThisInstallation(server);
            if (!installed) return here ? State.RegistrationRemaining : State.NotInstalled;
            if (here && (server["args"] is not JsonArray { Count: 1 } args || args[0] is not JsonValue argument
                || !argument.TryGetValue<string>(out var mode) || mode != "--mcp"))
                return State.Incomplete;
            if (!hasProviderSetup(here)) return here ? State.Incomplete : State.NotConnected;
            return here ? State.Connected : State.ConnectedElsewhere;
        }
        catch (Exception) { return installed ? State.Unreadable : State.NotInstalled; }
    }

    private static bool HasProviderSetup(bool here)
    {
        if (!File.Exists(AgentFile)) return false;
        var hooks = Read(HooksFile)?[Key] as JsonObject;
        return hooks != null && HasAntigravityGrant() && (!here || JsonNode.DeepEquals(hooks, AntigravityHooks()));
    }

    // Older installations pinned AGMEN_INSTANCE here. This executable now finds its
    // workspace from the live process tree, so the same registration works for every window.
    internal static bool UsesThisInstallation(JsonObject server) =>
        server["command"] is JsonValue value && value.TryGetValue<string>(out var command)
        && Path.IsPathFullyQualified(command)
        && string.Equals(Path.GetFullPath(command), Path.GetFullPath(ToolServer.Exe), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an agent's config still starts this executable, for the uninstaller. Kimi Code's can, from when Agmen ran it.</summary>
    internal static bool HasInstalledServerReference()
    {
        foreach (var file in new[] { McpFile, KimiCleanup.McpFile })
        {
            try
            {
                if (Read(file)?["mcpServers"]?[Key] is JsonObject server && UsesThisInstallation(server)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
            {
                // A partial or unreadable provider configuration cannot identify the executable being removed.
            }
        }
        return false;
    }

    public static string Describe(State state) => state switch
    {
        State.NotInstalled => "Antigravity isn't installed.",
        State.RegistrationRemaining => "Antigravity is unavailable. Disconnect to remove its saved Agmen connection.",
        State.Incomplete => "This copy's connection is incomplete. Connect to repair it or Disconnect to remove it.",
        State.Connected => "Connected to this copy of Agmen.",
        State.ConnectedElsewhere => "Connected to another copy of Agmen. Connect again to point it at this one.",
        State.Unreadable => $"Its config file isn't valid JSON, so Agmen leaves it alone. Fix {Shown(McpFile)} first.",
        _ => "Not connected. Its tabs can't show when they're working, and its sessions can't use Agmen's tools.",
    };

    /// <summary>
    /// Why a session of this agent that starts now has none of this copy's tools, and what to do,
    /// in words for its card; null when it has them. Antigravity reads Agmen's tool server from its
    /// global config, which names one copy of Agmen.
    /// </summary>
    public static string? ToolsMissingReason(AgentKind agent)
    {
        if (agent != AgentKind.Antigravity) return null;
        const string remedy = " Choose Connect agents… on the + menu, then restart this session.";
        switch (Current)
        {
            case State.Connected:
            case State.NotInstalled:
            case State.RegistrationRemaining:
            // Partly connected, such as hooks an older Agmen wrote: the tool server is this
            // copy's, so the session has the tools.
            case State.Incomplete:
                return null;
            case State.ConnectedElsewhere:
                return "Antigravity is connected to another copy of Agmen, so this session has none of this copy's tools." + remedy;
            case State.Unreadable:
                return "Agmen can't read Antigravity's config, so this session may have none of Agmen's tools.";
            default:
                return "Antigravity isn't connected to Agmen, so this session has none of Agmen's tools." + remedy;
        }
    }

    /// <summary>
    /// The Antigravity agent to start a session as: agmen when this copy of Agmen is connected,
    /// after bringing the agent file up to date with this version's guide. Null otherwise, so a
    /// session whose tools reach no Agmen isn't told it has them.
    /// </summary>
    public static string? SessionAgent()
    {
        string? name = null;
        try
        {
            EditConfig(() =>
            {
                if (Current != State.Connected) return;
                name = AgentGuide.AgentName;
                if (File.ReadAllText(AgentFile) != AgentGuide.AntigravityAgent()) WriteText(AgentFile, AgentGuide.AntigravityAgent());
            });
        }
        catch (Exception ex) { Log.Write($"connect: couldn't update {AgentFile}: {ex.Message}"); }
        return name;
    }

    /// <summary>Exactly what Connect writes, for the user to read before choosing.</summary>
    public static string Preview()
    {
        var sb = new StringBuilder();
        sb.Append(Shown(McpFile)).AppendLine(", under \"mcpServers\":");
        sb.Append($"\"{Key}\": ").AppendLine(ToolServer.Entry().ToJsonString(Indented));
        sb.AppendLine();
        sb.Append(Shown(HooksFile)).AppendLine(":");
        sb.Append($"\"{Key}\": ").AppendLine(AntigravityHooks().ToJsonString(Indented));
        sb.AppendLine();
        sb.Append(Shown(SettingsFile)).AppendLine(", under \"permissions\", \"allow\":");
        sb.AppendLine($"\"{AntigravityGrant}\"");
        sb.AppendLine();
        sb.Append(Shown(AgentFile)).AppendLine(", a new file:");
        sb.AppendLine(AgentGuide.AntigravityAgent());
        var shared = SharedEntries();
        if (shared.Count > 0)
        {
            sb.AppendLine();
            sb.Append(Shown(McpFile)).AppendLine(", also under \"mcpServers\", Claude Code's user-level MCP servers, "
                                                         + "unless it has them already under any name:");
            foreach (var (name, entry) in shared) sb.Append($"\"{name}\": ").AppendLine(entry.ToJsonString(Indented));
            sb.AppendLine();
        }
        sb.Append("Outside Agmen the agmen entries do nothing: the tool server offers no tools, so its permission covers nothing, "
                  + "the hooks exit at once, and the agmen agent is used only by sessions Agmen starts. "
                  + "The shared servers work in every session, as they do in Claude Code. Agmen keeps them in step with "
                  + "Claude Code's list before each session it starts, and Disconnect removes the ones it added.");
        return sb.ToString();
    }

    public static void Connect() => EditConfig(() =>
    {
        Update(McpFile, root => ObjectAt(root, "mcpServers")[Key] = ToolServer.Entry());
        ShareServers(again: true);
        Update(HooksFile, root => root[Key] = AntigravityHooks());
        Update(SettingsFile, root =>
        {
            var allow = ArrayAt(ObjectAt(root, "permissions"), "allow");
            if (!allow.Any(IsAgmenGrant)) allow.Add(AntigravityGrant);
        });
        WriteText(AgentFile, AgentGuide.AntigravityAgent());
        Log.Write($"connect: Antigravity now uses {ToolServer.Exe}");
    });

    public static void Disconnect() => EditConfig(() =>
    {
        UnshareServers(SharedRecordKey, McpFile, SharedRecordFile);
        Update(McpFile, root => (root["mcpServers"] as JsonObject)?.Remove(Key));
        if (File.Exists(HooksFile)) Update(HooksFile, root => root.Remove(Key));
        if (File.Exists(SettingsFile))
            Update(SettingsFile, root =>
            {
                if (root["permissions"]?["allow"] is JsonArray allow)
                    foreach (var grant in allow.Where(IsAgmenGrant).ToList()) allow.Remove(grant);
            });
        if (File.Exists(AgentFile)) File.Delete(AgentFile);
        // The agent has a folder of its own; leave it if the user put anything else there.
        if (Path.GetDirectoryName(AgentFile) is { } folder
            && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
        Log.Write("connect: Antigravity disconnected");
    });

    // Agent config files are user-global, including when workspaces run in parallel.
    internal static void EditConfig(Action edit)
    {
        using var mutex = new Mutex(false, "Agmen.AgentConfiguration",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Another workspace is updating the agent configuration.");
        }
        catch (AbandonedMutexException) { /* its owner exited; this thread now holds the mutex */ }
        try { edit(); }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>One hook per event that tells Agmen a session started, a model call began, or a turn ended.</summary>
    private static JsonObject AntigravityHooks()
    {
        var hooks = new JsonObject();
        foreach (var evt in AntigravityEvents)
            hooks[evt] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["command"] = ToolServer.AntigravityHookCommand(evt),
                ["timeout"] = 10,
            });
        return hooks;
    }

    private static bool HasAntigravityGrant() =>
        Read(SettingsFile)?["permissions"]?["allow"] is JsonArray allow && allow.Any(IsAgmenGrant);

    private static bool IsAgmenGrant(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var grant) && grant == AntigravityGrant;

    // ------------------------------------------------------------ shared MCP servers

    /// <summary>What Agmen added to an agent's MCP config, as it wrote it, and the names the user removed since, by the agent's id.</summary>
    internal static string SharedRecordFile => Path.Combine(AppPaths.FamilyDir, "shared-servers.json");
    private static string SharedRecordKey => AgentProfiles.Id(AgentKind.Antigravity);

    private static List<(string Name, JsonObject Entry)> SharedEntries() =>
        SharedServers.Load().Select(s => (s.Name, Entry: SharedServers.AntigravityEntry(s)))
            .Where(s => s.Entry is not null).Select(s => (s.Name, s.Entry!)).ToList();

    /// <summary>Before one of Antigravity's sessions starts: keep its config in step with the shared servers, if this copy is connected.</summary>
    public static void KeepServersShared()
    {
        try { EditConfig(() => { if (Current == State.Connected) ShareServers(again: false); }); }
        catch (Exception ex) { Log.Write($"connect: couldn't share MCP servers with Antigravity: {ex.Message}"); }
    }

    /// <summary>
    /// Add the shared servers Antigravity's config lacks, and update or remove the ones Agmen added
    /// before. A server the user has under any name stays as it is, and so does one Agmen added that
    /// the user has changed since. One they removed stays removed until they Connect again.
    /// </summary>
    private static void ShareServers(bool again)
    {
        var records = Read(SharedRecordFile) ?? new JsonObject();
        var before = records.ToJsonString();
        var record = ObjectAt(records, SharedRecordKey);
        var added = ObjectAt(record, "added");
        var declined = ArrayAt(record, "declined");
        if (again) declined.Clear();
        var servers = Read(McpFile)?["mcpServers"] as JsonObject ?? new JsonObject();
        var wanted = SharedEntries().ToDictionary(s => s.Name, s => s.Entry);
        var changes = new Dictionary<string, JsonObject?>();   // null removes

        foreach (var (name, written) in added.ToList())
        {
            added.Remove(name);
            if (servers[name] is not JsonObject current)
            {
                if (!again && !Declined(name)) declined.Add(name);
                continue;
            }
            if (!JsonNode.DeepEquals(current, written)) continue;   // changed by the user, so theirs now
            if (!wanted.TryGetValue(name, out var entry)) changes[name] = null;
            else
            {
                if (!JsonNode.DeepEquals(entry, written)) changes[name] = entry;
                added[name] = entry.DeepClone();
            }
        }
        foreach (var (name, entry) in wanted)
        {
            if (added.ContainsKey(name) || servers.ContainsKey(name) || Declined(name)) continue;
            if (servers.Any(s => !(changes.TryGetValue(s.Key, out var c) && c is null) && SharedServers.SameServer(s.Value, entry))) continue;
            changes[name] = entry;
            added[name] = entry.DeepClone();
        }

        if (changes.Count > 0)
        {
            Update(McpFile, root =>
            {
                var all = ObjectAt(root, "mcpServers");
                foreach (var (name, entry) in changes)
                    if (entry is null) all.Remove(name);
                    else all[name] = entry.DeepClone();
            });
            Log.Write("connect: Antigravity servers "
                      + string.Join(", ", changes.Select(c => (c.Value is null ? "-" : "+") + c.Key)));
        }
        if (records.ToJsonString() != before) WriteText(SharedRecordFile, records.ToJsonString(Indented) + "\n");

        bool Declined(string name) => declined.Any(d => d is JsonValue v && v.TryGetValue<string>(out var s) && s == name);
    }

    /// <summary>Remove the shared servers Agmen added that the user left as they were, and forget the agent's record.</summary>
    internal static void UnshareServers(string recordKey, string mcpFile, string recordFile)
    {
        var records = Read(recordFile) ?? new JsonObject();
        if (records[recordKey]?["added"] is JsonObject added
            && Read(mcpFile)?["mcpServers"] is JsonObject servers)
        {
            var ours = added.Where(a => servers[a.Key] is JsonObject current && JsonNode.DeepEquals(current, a.Value))
                .Select(a => a.Key).ToList();
            if (ours.Count > 0)
                Update(mcpFile, root =>
                {
                    if (root["mcpServers"] is JsonObject all) foreach (var name in ours) all.Remove(name);
                });
        }
        if (records.Remove(recordKey)) WriteText(recordFile, records.ToJsonString(Indented) + "\n");
    }

    // ------------------------------------------------------------ JSON config files

    /// <summary>Change one config file, keeping everything else in it; a file that isn't valid JSON throws and stays as it is.</summary>
    internal static void Update(string path, Action<JsonObject> change)
    {
        var root = Read(path) ?? new JsonObject();
        BackUp(path);
        change(root);
        WriteText(path, root.ToJsonString(Indented) + "\n");
    }

    /// <summary>Keep the file as it was before Agmen first changed it.</summary>
    internal static void BackUp(string path)
    {
        if (File.Exists(path) && !File.Exists(path + ".agmen-backup")) File.Copy(path, path + ".agmen-backup");
    }

    internal static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".agmen-tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>The object under a key, added when missing. A node can have only one parent, so an existing one is never set again.</summary>
    private static JsonObject ObjectAt(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject existing) return existing;
        var added = new JsonObject();
        parent[key] = added;
        return added;
    }

    private static JsonArray ArrayAt(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray existing) return existing;
        var added = new JsonArray();
        parent[key] = added;
        return added;
    }

    internal static JsonObject? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return null;
        return JsonNode.Parse(text) as JsonObject ?? throw new JsonException($"{path} isn't a JSON object.");
    }

    /// <summary>A path under the user's folder as the window shows it.</summary>
    internal static string Shown(string path) => path.StartsWith(Home, StringComparison.OrdinalIgnoreCase) ? "~" + path[Home.Length..] : path;
}
