using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agmen.Agents;

namespace Agmen.Inspect;

/// <summary>What one record of a conversation is, as the inspector sorts them.</summary>
public enum EntryKind { User, Assistant, Thinking, ToolCall, ToolResult, Added, Summary }

/// <summary>
/// One record of the conversation: its size, the part of it the model sees (an agent cuts long
/// tool output short, and an image costs about the same whatever its size), and its text up to
/// <see cref="SessionInspection.KeptText"/>.
/// </summary>
public sealed record InspectEntry(EntryKind Kind, DateTimeOffset? At, string? Name, long Chars, long Counted, string Text);

/// <summary>A tool the agent was given, under its MCP server or "built-in", with the size of its definition.</summary>
public sealed record InspectTool(string Name, string Group, long Chars, string Description);

/// <summary>How full the context was at one request to the model.</summary>
public sealed record InspectUsage(DateTimeOffset? At, long Context, long Output);

/// <summary>An instruction file the agent reads by convention, and whether its transcript says it was loaded.</summary>
public sealed record InstructionFile(string Path, string Kind, long Chars, bool? Loaded);

/// <summary>
/// What a session's own files say about it: its system prompt, its tools, its instruction files,
/// how full its context is and what fills it, and every record of its conversation. Read from
/// the transcript each agent keeps (Claude Code's JSONL, Codex's rollout, Kimi Code's
/// wire.jsonl, Antigravity's transcript.jsonl) and, for what a transcript leaves out, from the
/// agent's own config and caches.
/// </summary>
public sealed class SessionInspection
{
    /// <summary>The most text kept per record; its size is counted in full.</summary>
    public const int KeptText = 24_000;

    /// <summary>What an image counts for in the context, in characters of text: about 1,500 tokens.</summary>
    internal const int ImageChars = 6_000;

    /// <summary>The most of one tool's output the model sees: Codex cuts it at 10,000 tokens, the others at about 25,000.</summary>
    private long OutputLimit => Agent == AgentKind.Codex ? 40_000 : 100_000;

    public AgentKind Agent { get; init; }
    public string? Transcript { get; set; }
    public long TranscriptBytes { get; set; }
    public string? SessionId { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? Mode { get; set; }
    public string? Version { get; set; }
    public string? SystemPrompt { get; set; }
    public string? SystemPromptNote { get; set; }
    public List<InspectTool> Tools { get; } = new();
    public string? ToolsNote { get; set; }
    /// <summary>Tools the agent knows by name only and loads when the model asks for them (Claude Code's deferred tools).</summary>
    public SortedSet<string> Deferred { get; } = new(StringComparer.Ordinal);
    public List<(string Server, string Problem)> FailedServers { get; } = new();
    public string? Skills { get; set; }
    /// <summary>Instruction files the transcript names as loaded.</summary>
    public HashSet<string> LoadedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<InstructionFile> Instructions { get; set; } = new();
    public List<InspectEntry> Entries { get; } = new();
    /// <summary>The first record still in the context: the one after the last compaction.</summary>
    public int InContextFrom { get; set; }
    public int Compactions { get; set; }
    public List<InspectUsage> Usage { get; } = new();
    public long ContextWindow { get; set; }
    public double? CostUsd { get; set; }
    public DateTimeOffset? Started { get; set; }
    public int Turns { get; set; }
    public string? Problem { get; set; }

    public long ContextNow => Usage.Count > 0 ? Usage[^1].Context : 0;

    /// <summary>Antigravity reaches MCP tools through one tool of its own, so their definitions stay out of its context.</summary>
    public bool ToolsInContext => Agent != AgentKind.Antigravity;
    public long OutputTotal => Usage.Sum(u => u.Output);

    // ------------------------------------------------------------ reading

    /// <summary>Read a session's transcript. Never throws: what went wrong is in <see cref="Problem"/>.</summary>
    public static SessionInspection Read(AgentKind agent, string? transcript, string cwd, CancellationToken cancel = default)
    {
        var s = new SessionInspection { Agent = agent, Transcript = transcript };
        try
        {
            if (transcript is not null && File.Exists(transcript))
            {
                s.TranscriptBytes = new FileInfo(transcript).Length;
                using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                s.ReadLines(stream, cancel);
                s.Done();
            }
            else s.Problem = transcript is null ? "The agent hasn't recorded this conversation yet: it writes its transcript after the first message."
                : $"The transcript isn't there any more: {transcript}";
            if (agent == AgentKind.Antigravity) s.AntigravityTools();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { s.Problem = $"Couldn't read the transcript: {ex.Message}"; }
        s.Instructions = InstructionFiles(agent, cwd, s.LoadedFiles);
        s.SystemPromptNote ??= s.SystemPrompt is null ? agent switch
        {
            AgentKind.Antigravity => "Antigravity doesn't record its system prompt.",
            _ => "This transcript doesn't record the system prompt. Newer versions of the agent do.",
        } : null;
        return s;
    }

    /// <summary>Read records from a stream of JSONL, one per line. Tests feed it lines directly.</summary>
    internal void ReadLines(Stream stream, CancellationToken cancel = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var claudeMessages = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancel.ThrowIfCancellationRequested();
            if (line.Length < 2) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) continue;
                switch (Agent)
                {
                    case AgentKind.Claude: Claude(r, claudeMessages); break;
                    case AgentKind.Codex: Codex(r); break;
                    case AgentKind.Kimi: Kimi(r); break;
                    case AgentKind.Antigravity: Antigravity(r); break;
                }
            }
        }
    }

    // ---- Claude Code

    private void Claude(JsonElement r, HashSet<string> seenMessages)
    {
        // A subagent's records belong to its own context.
        if (r.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return;
        var at = Time(Str(r, "timestamp"));
        if (Started is null && at is not null) Started = at;
        Version = Str(r, "version") ?? Version;
        SessionId ??= Str(r, "sessionId");
        switch (Str(r, "type"))
        {
            case "api-request-shape" when r.TryGetProperty("shape", out var shape):
                if (shape.TryGetProperty("system", out var system) && system.ValueKind == JsonValueKind.Array)
                    SystemPrompt = string.Join("\n\n", system.EnumerateArray().Select(b => Str(b, "text")).OfType<string>());
                if (shape.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
                {
                    Tools.Clear();
                    foreach (var t in tools.EnumerateArray())
                        if (Str(t, "name") is { } name) Tools.Add(new InspectTool(name, GroupOf(name), t.GetRawText().Length, FirstLine(Str(t, "description"))));
                }
                return;
            case "permission-mode":
                Mode = Str(r, "permissionMode") ?? Mode;
                return;
            case "cost-state" when r.TryGetProperty("totalCostUSD", out var cost) && cost.ValueKind == JsonValueKind.Number:
                CostUsd = cost.GetDouble();
                return;
            case "system" when Str(r, "subtype") == "compact_boundary":
                Compact();
                return;
            case "attachment" when r.TryGetProperty("attachment", out var a):
                ClaudeAttachment(r, a, at);
                return;
            case "user" when r.TryGetProperty("message", out var m):
                if (r.TryGetProperty("isCompactSummary", out var cs) && cs.ValueKind == JsonValueKind.True)
                {
                    Add(EntryKind.Summary, at, "Summary of the earlier conversation", AgentTranscripts.TextOf(m) ?? "");
                    return;
                }
                if (m.TryGetProperty("content", out var uc) && uc.ValueKind == JsonValueKind.String)
                {
                    var text = uc.GetString() ?? "";
                    bool meta = r.TryGetProperty("isMeta", out var im) && im.ValueKind == JsonValueKind.True;
                    if (meta || text.StartsWith("<command-", StringComparison.Ordinal) || text.StartsWith("<local-command", StringComparison.Ordinal))
                        Add(EntryKind.Added, at, meta ? "Added by Claude Code" : "Command", text);
                    else { Add(EntryKind.User, at, null, text); Turns++; }
                    return;
                }
                if (uc.ValueKind != JsonValueKind.Array) return;
                foreach (var b in uc.EnumerateArray())
                    switch (Str(b, "type"))
                    {
                        case "text":
                            Add(EntryKind.User, at, null, Str(b, "text") ?? "");
                            Turns++;
                            break;
                        case "tool_result":
                            var result = ResultText(b);
                            Add(EntryKind.ToolResult, at, null, result, Images(result));
                            break;
                        case "image":
                            Add(EntryKind.User, at, "image", "[image]", 1);
                            break;
                    }
                return;
            case "assistant" when r.TryGetProperty("message", out var m):
                Model = Str(m, "model") is { } model && model != "<synthetic>" ? model : Model;
                if (Str(m, "id") is { } id && seenMessages.Add(id) && m.TryGetProperty("usage", out var u))
                {
                    long context = Long(u, "input_tokens") + Long(u, "cache_read_input_tokens") + Long(u, "cache_creation_input_tokens");
                    if (context > 0) Usage.Add(new InspectUsage(at, context, Long(u, "output_tokens")));
                }
                if (!m.TryGetProperty("content", out var ac) || ac.ValueKind != JsonValueKind.Array) return;
                foreach (var b in ac.EnumerateArray())
                    switch (Str(b, "type"))
                    {
                        case "text": Add(EntryKind.Assistant, at, null, Str(b, "text") ?? ""); break;
                        case "thinking": Add(EntryKind.Thinking, at, null, Str(b, "thinking") ?? ""); break;
                        case "redacted_thinking": Add(EntryKind.Thinking, at, "redacted", ""); break;
                        case "tool_use":
                            Add(EntryKind.ToolCall, at, Str(b, "name"), b.TryGetProperty("input", out var input) ? input.GetRawText() : "");
                            break;
                    }
                return;
        }
    }

    private void ClaudeAttachment(JsonElement r, JsonElement a, DateTimeOffset? at)
    {
        var kind = Str(a, "type");
        switch (kind)
        {
            case "deferred_tools_delta":
                foreach (var n in Strings(a, "addedNames")) Deferred.Add(n);
                foreach (var n in Strings(a, "removedNames")) Deferred.Remove(n);
                break;
            case "skill_listing":
                Skills = Str(a, "content") ?? Skills;
                break;
            case "instructions" when a.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array:
                foreach (var f in files.EnumerateArray())
                    if (Str(f, "path") is { } path) LoadedFiles.Add(path);
                break;
            case "model" when a.TryGetProperty("identity", out var identity):
                Model = Str(identity, "modelId") ?? Model;
                break;
        }
        // What the agent put into the conversation: reminders, files, memory, notices.
        if (r.TryGetProperty("rendered", out var rendered) && rendered.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in rendered.EnumerateArray())
                if (Str(part, "content") is { } content) sb.Append(content).Append('\n');
            if (sb.Length > 0) Add(EntryKind.Added, at, kind, sb.ToString().TrimEnd());
        }
    }

    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var c)) return "";
        if (c.ValueKind == JsonValueKind.String) return c.GetString() ?? "";
        if (c.ValueKind != JsonValueKind.Array) return c.GetRawText();
        var sb = new StringBuilder();
        foreach (var part in c.EnumerateArray())
            sb.Append(Str(part, "type") == "text" ? Str(part, "text") : $"[{Str(part, "type")}]").Append('\n');
        return sb.ToString().TrimEnd();
    }

    /// <summary>A Codex tool's output: a string, or a list of text and image parts.</summary>
    private static (string Text, int Images) OutputOf(JsonElement p)
    {
        if (!p.TryGetProperty("output", out var o)) return ("", 0);
        if (o.ValueKind == JsonValueKind.String) return (o.GetString() ?? "", 0);
        if (o.ValueKind == JsonValueKind.Object && Str(o, "content") is { } content) return (content, 0);
        if (o.ValueKind != JsonValueKind.Array) return (o.GetRawText(), 0);
        var sb = new StringBuilder();
        int images = 0;
        foreach (var part in o.EnumerateArray())
            if (Str(part, "type") is "input_image" or "image") { images++; sb.Append("[image]\n"); }
            else sb.Append(Str(part, "text") ?? part.GetRawText()).Append('\n');
        return (sb.ToString().TrimEnd(), images);
    }

    // ---- Codex

    private static readonly Regex CodexTag = new(@"^\s*<([a-z_ ]+)[\s>]", RegexOptions.Compiled);

    private void Codex(JsonElement r)
    {
        var at = Time(Str(r, "timestamp"));
        if (Started is null && at is not null) Started = at;
        r.TryGetProperty("payload", out var p);
        switch (Str(r, "type"))
        {
            case "session_meta":
                SessionId = Str(p, "id") ?? SessionId;
                Version = Str(p, "cli_version") ?? Version;
                if (p.TryGetProperty("base_instructions", out var bi))
                    SystemPrompt = bi.ValueKind == JsonValueKind.String ? bi.GetString() : Str(bi, "text");
                return;
            case "turn_context":
                Model = Str(p, "model") ?? Model;
                Effort = Str(p, "effort") ?? Effort;
                var sandbox = p.TryGetProperty("sandbox_policy", out var sp) ? Str(sp, "type") ?? Str(sp, "mode") : null;
                var approval = Str(p, "approval_policy");
                if (sandbox is not null || approval is not null)
                    Mode = string.Join(", ", new[] { sandbox is null ? null : $"sandbox {sandbox}", approval is null ? null : $"approvals {approval}" }.OfType<string>());
                return;
            case "compacted":
                Compact();
                if (Str(p, "message") is { Length: > 0 } summary) Add(EntryKind.Summary, at, "Summary of the earlier conversation", summary);
                // What replaced the conversation: the context carries on from these.
                if (p.TryGetProperty("replacement_history", out var kept) && kept.ValueKind == JsonValueKind.Array)
                    foreach (var item in kept.EnumerateArray()) CodexItem(item, at);
                return;
            case "world_state" when p.TryGetProperty("state", out var state):
                if (state.TryGetProperty("host_skills", out var hs) && Str(hs, "body") is { Length: > 0 } body) Skills = body;
                return;
            case "event_msg" when Str(p, "type") == "token_count" && p.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object:
                if (info.TryGetProperty("model_context_window", out var w) && w.ValueKind == JsonValueKind.Number) ContextWindow = w.GetInt64();
                // Codex often reports the same count twice.
                long total = info.TryGetProperty("total_token_usage", out var all) ? Long(all, "total_tokens") : -2;
                if (total == _lastCodexTotal) return;
                _lastCodexTotal = total;
                if (info.TryGetProperty("last_token_usage", out var last) && Long(last, "input_tokens") is > 0 and var input)
                    Usage.Add(new InspectUsage(at, input, Long(last, "output_tokens")));
                return;
            case "event_msg" when Str(p, "type") == "task_started":
                Turns++;
                return;
            case "response_item":
                CodexItem(p, at);
                return;
        }
    }

    private void CodexItem(JsonElement p, DateTimeOffset? at)
    {
        switch (Str(p, "type"))
        {
            case "message":
                var role = Str(p, "role");
                var text = AgentTranscripts.TextOf(p) ?? "";
                if (role == "assistant") { Add(EntryKind.Assistant, at, null, text); _assistants++; }
                else if (role == "developer")
                {
                    // Codex's own instructions, and Agmen's, sit in developer messages at the start.
                    if (_assistants == 0) _developer.Append(text).Append("\n\n");
                    else Add(EntryKind.Added, at, "developer instructions", text);
                }
                else if (role == "user")
                {
                    var tag = CodexTag.Match(text);
                    if (tag.Success) Add(EntryKind.Added, at, tag.Groups[1].Value, text);
                    else Add(EntryKind.User, at, null, text);
                }
                return;
            case "reasoning":
                var summary = p.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Array
                    ? string.Join("\n", s.EnumerateArray().Select(x => Str(x, "text")).OfType<string>()) : "";
                long hidden = Str(p, "encrypted_content")?.Length ?? 0;
                // Codex keeps its reasoning encrypted; its size is about three quarters of the encoded text.
                long size = Math.Max(summary.Length, hidden * 3 / 4);
                Entries.Add(new InspectEntry(EntryKind.Thinking, at, summary.Length == 0 ? "encrypted" : null, size, size, Keep(summary)));
                return;
            case "function_call" or "custom_tool_call" or "local_shell_call" or "web_search_call":
                Add(EntryKind.ToolCall, at, Str(p, "name") ?? Str(p, "type"), Str(p, "arguments") ?? Str(p, "input") ?? (p.TryGetProperty("action", out var action) ? action.GetRawText() : ""));
                return;
            case "function_call_output" or "custom_tool_call_output":
                var (output, images) = OutputOf(p);
                Add(EntryKind.ToolResult, at, null, output, images);
                return;
            case "additional_tools" when p.TryGetProperty("tools", out var tools):
                Tools.Clear();
                AddCodexTools(tools, null);
                return;
        }
    }

    private readonly StringBuilder _developer = new();
    private int _assistants;
    private long _lastCodexTotal = -1;

    private void AddCodexTools(JsonElement tools, string? space)
    {
        if (tools.ValueKind != JsonValueKind.Array) return;
        foreach (var t in tools.EnumerateArray())
        {
            if (Str(t, "type") == "namespace" && t.TryGetProperty("tools", out var inner))
            {
                var name = Str(t, "name");
                AddCodexTools(inner, name is null or "functions" ? space : name);
                continue;
            }
            if (Str(t, "name") is not { } tool) continue;
            var group = space is not null ? Server(space) : GroupOf(tool);
            Tools.Add(new InspectTool(tool, group, t.GetRawText().Length, FirstLine(Str(t, "description"))));
        }
    }

    // ---- Kimi Code

    private void Kimi(JsonElement r)
    {
        DateTimeOffset? at = r.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        if (Started is null && at is not null) Started = at;
        // Only the main agent's records: a subagent keeps its own context.
        if (Str(r, "agentId") is { } agentId && agentId != "main") return;
        switch (Str(r, "type"))
        {
            case "profile.bind":
                SystemPrompt = Str(r, "systemPrompt") ?? SystemPrompt;
                Model = Str(r, "modelAlias") ?? Model;
                Effort = Str(r, "thinkingEffort") ?? Effort;
                return;
            case "permission.set_mode":
                Mode = Str(r, "mode") ?? Mode;
                return;
            case "llm.tools_snapshot" when r.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array:
                Tools.Clear();
                foreach (var tool in tools.EnumerateArray())
                    if (Str(tool, "name") is { } name) Tools.Add(new InspectTool(name, GroupOf(name), tool.GetRawText().Length, FirstLine(Str(tool, "description"))));
                return;
            case "mcp.server_failed":
                if (Str(r, "serverName") is { } server) FailedServers.Add((server, FirstLine(Str(r, "error"))));
                return;
            case "changeNotifier.snapshot" when r.TryGetProperty("agentsMdFiles", out var files) && files.ValueKind == JsonValueKind.Object:
                foreach (var f in files.EnumerateObject()) LoadedFiles.Add(f.Name);
                return;
            case "usage.record" when r.TryGetProperty("usage", out var u):
                long context = Long(u, "inputOther") + Long(u, "inputCacheRead") + Long(u, "inputCacheCreation");
                if (context > 0) Usage.Add(new InspectUsage(at, context, Long(u, "output")));
                return;
            case "context.compacted" or "context.compact" or "compaction.completed":
                Compact();
                return;
            case "turn.prompt":
                Turns++;
                return;
            // Older versions record whole messages; newer ones the context as it is built.
            case "agent.message.appended" when r.TryGetProperty("message", out var outer) && outer.TryGetProperty("message", out var m):
                _kimiMessages = true;
                KimiMessage(m, at, Entries);
                return;
            case "context.append_message" when r.TryGetProperty("message", out var m):
                KimiMessage(m, at, _kimiContext);
                return;
            case "context.append_loop_event" when r.TryGetProperty("event", out var e):
                KimiEvent(e, at);
                return;
        }
    }

    private bool _kimiMessages;
    private readonly List<InspectEntry> _kimiContext = new();

    private void KimiEvent(JsonElement e, DateTimeOffset? at)
    {
        switch (Str(e, "type"))
        {
            case "content.part" when e.TryGetProperty("part", out var part):
                if (Str(part, "type") == "think" && Str(part, "think") is { Length: > 0 } think) Add(EntryKind.Thinking, at, null, think, into: _kimiContext);
                else if (Str(part, "type") == "text" && Str(part, "text") is { Length: > 0 } text) Add(EntryKind.Assistant, at, null, text, into: _kimiContext);
                break;
            case "tool.call":
                Add(EntryKind.ToolCall, at, Str(e, "name"), e.TryGetProperty("args", out var args) ? args.GetRawText() : "", into: _kimiContext);
                break;
            case "tool.result" when e.TryGetProperty("result", out var result):
                var output = Str(result, "output") ?? (result.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
                    ? string.Join("\n", c.EnumerateArray().Select(x => Str(x, "text") ?? $"[{Str(x, "type")}]")) : result.GetRawText());
                Add(EntryKind.ToolResult, at, null, output, Images(output), _kimiContext);
                break;
        }
    }

    private void KimiMessage(JsonElement m, DateTimeOffset? at, List<InspectEntry> into)
    {
        var role = Str(m, "role");
        if (m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var b in content.EnumerateArray())
                switch (role, Str(b, "type"))
                {
                    case ("user", "text"): Add(EntryKind.User, at, null, Str(b, "text") ?? "", into: into); break;
                    case ("assistant", "text"): Add(EntryKind.Assistant, at, null, Str(b, "text") ?? "", into: into); break;
                    case ("assistant", "think"):
                        if (Str(b, "think") is { Length: > 0 } think) Add(EntryKind.Thinking, at, null, think, into: into);
                        break;
                    case ("tool", "text"): Add(EntryKind.ToolResult, at, null, Str(b, "text") ?? "", into: into); break;
                    case ("system", "text"): Add(EntryKind.Added, at, "system", Str(b, "text") ?? "", into: into); break;
                    case ("user" or "tool", _): Add(EntryKind.User, at, Str(b, "type"), $"[{Str(b, "type")}]", 1, into); break;
                }
        if (m.TryGetProperty("toolCalls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            foreach (var call in calls.EnumerateArray())
                Add(EntryKind.ToolCall, at, Str(call, "name"), Str(call, "arguments") ?? "", into: into);
    }

    // ---- Antigravity

    private static readonly Regex UserRequest = new(@"<USER_REQUEST>\s*([\s\S]*?)\s*</USER_REQUEST>", RegexOptions.Compiled);

    private void Antigravity(JsonElement r)
    {
        var at = Time(Str(r, "created_at"));
        if (Started is null && at is not null) Started = at;
        var content = Str(r, "content") ?? "";
        switch (Str(r, "type"))
        {
            case "USER_INPUT":
                var match = UserRequest.Match(content);
                if (match.Success)
                {
                    Add(EntryKind.User, at, null, match.Groups[1].Value);
                    var rest = content.Remove(match.Index, match.Length).Trim();
                    if (rest.Length > 0) Add(EntryKind.Added, at, "added by Antigravity", rest);
                }
                else Add(EntryKind.User, at, null, content);
                Turns++;
                return;
            case "PLANNER_RESPONSE":
                Model = Str(r, "model") ?? Model;
                long context = Long(r, "input_tokens") + Long(r, "cache_read_tokens");
                if (context > 0) Usage.Add(new InspectUsage(at, context, Long(r, "output_tokens")));
                if (Str(r, "thinking") is { Length: > 0 } thinking) Add(EntryKind.Thinking, at, null, thinking);
                if (content.Length > 0) Add(EntryKind.Assistant, at, null, content);
                if (r.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    foreach (var call in calls.EnumerateArray())
                        Add(EntryKind.ToolCall, at, Str(call, "name"), call.TryGetProperty("args", out var args) ? args.GetRawText() : "");
                return;
            case "CHECKPOINT" or "CONVERSATION_HISTORY" or "COMPACTION":
                Compact();
                if (content.Length > 0) Add(EntryKind.Summary, at, "Summary of the earlier conversation", content);
                return;
            default:
                if (content.Length > 0) Add(EntryKind.ToolResult, at, Str(r, "type")?.ToLowerInvariant(), content);
                return;
        }
    }

    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Antigravity keeps the tool definitions of each MCP server it connects to in a folder of its own.</summary>
    private void AntigravityTools(string? home = null)
    {
        var root = Path.Combine(home ?? Home, ".gemini", "antigravity-cli", "mcp");
        if (!Directory.Exists(root)) { ToolsNote = "Antigravity doesn't record its tools."; return; }
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    var text = File.ReadAllText(file);
                    using var doc = JsonDocument.Parse(text);
                    if (Str(doc.RootElement, "name") is { } name)
                        Tools.Add(new InspectTool(name, Server(Path.GetFileName(dir)), text.Length, FirstLine(Str(doc.RootElement, "description"))));
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }
        ToolsNote = "Antigravity records the tools of its MCP servers, not its built-in ones.";
    }

    // ------------------------------------------------------------ instruction files

    /// <summary>
    /// The instruction files an agent reads at the start of a session in this folder, by its own
    /// conventions: the user's own file, then each folder from the drive or repository root down
    /// to the session's. Only files that exist are listed.
    /// </summary>
    public static List<InstructionFile> InstructionFiles(AgentKind agent, string cwd, IReadOnlySet<string>? loaded = null, string? home = null)
    {
        home ??= Home;
        var list = new List<InstructionFile>();
        void Add(string path, string kind)
        {
            try
            {
                if (!File.Exists(path) || list.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) return;
                // A transcript names some of the files it loads, so only a yes is certain.
                bool? was = loaded?.Contains(path) == true ? true : null;
                list.Add(new InstructionFile(path, kind, new FileInfo(path).Length, was));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        var folders = FoldersDown(cwd, agent == AgentKind.Claude);
        switch (agent)
        {
            case AgentKind.Claude:
                Add(Path.Combine(home, ".claude", "CLAUDE.md"), "Yours, for every project");
                foreach (var dir in folders)
                {
                    Add(Path.Combine(dir, "CLAUDE.md"), "Project");
                    Add(Path.Combine(dir, ".claude", "CLAUDE.md"), "Project");
                    Add(Path.Combine(dir, "CLAUDE.local.md"), "Yours, for this project");
                }
                var memory = Path.Combine(home, ".claude", "projects", ClaudeSlug(cwd), "memory");
                Add(Path.Combine(memory, "MEMORY.md"), "Claude's auto memory");
                if (Directory.Exists(memory))
                    foreach (var file in Directory.EnumerateFiles(memory, "*.md").Where(f => !f.EndsWith("MEMORY.md", StringComparison.OrdinalIgnoreCase)).Order())
                        Add(file, "Auto memory, read when relevant");
                break;
            case AgentKind.Codex:
                var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } ch ? ch : Path.Combine(home, ".codex");
                Add(Path.Combine(codexHome, "AGENTS.override.md"), "Yours, for every project");
                if (!list.Any()) Add(Path.Combine(codexHome, "AGENTS.md"), "Yours, for every project");
                foreach (var dir in folders)
                {
                    int before = list.Count;
                    Add(Path.Combine(dir, "AGENTS.override.md"), "Project");
                    if (list.Count == before) Add(Path.Combine(dir, "AGENTS.md"), "Project");
                }
                break;
            case AgentKind.Kimi:
                Add(Path.Combine(home, ".kimi-code", "AGENTS.md"), "Yours, for every project");
                foreach (var dir in folders) Add(Path.Combine(dir, "AGENTS.md"), "Project");
                break;
            case AgentKind.Antigravity:
                Add(Path.Combine(home, ".gemini", "GEMINI.md"), "Yours, for every project");
                foreach (var dir in folders)
                {
                    Add(Path.Combine(dir, "GEMINI.md"), "Project");
                    Add(Path.Combine(dir, "AGENTS.md"), "Project");
                }
                break;
        }
        return list;
    }

    /// <summary>
    /// The folders from the repository root (or for Claude Code, the drive root) down to the
    /// session's folder. Codex, Kimi Code and Antigravity stop at the repository root.
    /// </summary>
    internal static List<string> FoldersDown(string cwd, bool fromDrive)
    {
        var chain = new List<string>();
        try
        {
            for (var dir = new DirectoryInfo(cwd); dir is not null; dir = dir.Parent)
            {
                chain.Add(dir.FullName);
                if (!fromDrive && (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))) break;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException) { }
        // Without a repository, the others read only the session's own folder.
        if (!fromDrive && chain.Count > 0 && !chain.Any(d => Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git"))))
            chain = chain.Take(1).ToList();
        chain.Reverse();
        return chain;
    }

    /// <summary>The folder name Claude Code gives a project under ~/.claude/projects.</summary>
    internal static string ClaudeSlug(string cwd) => Regex.Replace(cwd, "[^A-Za-z0-9]", "-");

    // ------------------------------------------------------------ what fills the context

    public sealed record Part(string Name, long Chars, long Tokens);

    /// <summary>
    /// What the context holds: the system prompt, the tool definitions, and each kind of record
    /// since the last compaction. The agent counts only the whole, so each part's tokens are its
    /// share of the text applied to that count, or about four characters a token when the
    /// agent records no count.
    /// </summary>
    public List<Part> Breakdown()
    {
        long Sum(params EntryKind[] kinds) => Entries.Skip(InContextFrom).Where(e => kinds.Contains(e.Kind)).Sum(e => e.Counted);
        var chars = new (string Name, long Chars)[]
        {
            ("System prompt", SystemPrompt?.Length ?? 0),
            ("Tool definitions", ToolsInContext ? Tools.Sum(t => t.Chars) : 0),
            ("Added by the agent", Sum(EntryKind.Added, EntryKind.Summary)),
            ("Your messages", Sum(EntryKind.User)),
            ("Replies", Sum(EntryKind.Assistant)),
            ("Thinking", Sum(EntryKind.Thinking)),
            ("Tool calls", Sum(EntryKind.ToolCall)),
            ("Tool results", Sum(EntryKind.ToolResult)),
        };
        long all = Math.Max(1, chars.Sum(c => c.Chars));
        return chars.Select(c => new Part(c.Name, c.Chars, ContextNow > 0 ? (long)Math.Round((double)ContextNow * c.Chars / all) : c.Chars / 4)).ToList();
    }

    /// <summary>Finish after reading: Codex's opening developer messages join its system prompt.</summary>
    internal SessionInspection Done()
    {
        if (Agent == AgentKind.Kimi && !_kimiMessages) Entries.AddRange(_kimiContext);
        _kimiContext.Clear();
        if (Agent == AgentKind.Codex && _developer.Length > 0)
        {
            var developer = _developer.ToString().TrimEnd();
            SystemPrompt = SystemPrompt is null ? developer : SystemPrompt + "\n\n----- developer instructions -----\n\n" + developer;
            _developer.Clear();
        }
        return this;
    }

    /// <summary>The tool calls made, by tool: how many, and the size of what they returned.</summary>
    public List<(string Name, int Calls, long ResultChars)> ToolCalls()
    {
        var calls = new Dictionary<string, (int Calls, long Result)>(StringComparer.Ordinal);
        string? last = null;
        foreach (var e in Entries)
        {
            if (e.Kind == EntryKind.ToolCall)
            {
                last = e.Name ?? "?";
                var c = calls.GetValueOrDefault(last);
                calls[last] = (c.Calls + 1, c.Result);
            }
            else if (e.Kind == EntryKind.ToolResult && last is not null)
            {
                var c = calls[last];
                calls[last] = (c.Calls, c.Result + e.Chars);
            }
        }
        return calls.Select(kv => (kv.Key, kv.Value.Calls, kv.Value.Result)).OrderByDescending(x => x.Calls).ThenBy(x => x.Key).ToList();
    }

    // ------------------------------------------------------------ helpers

    private void Compact()
    {
        Compactions++;
        InContextFrom = Entries.Count;
    }

    private void Add(EntryKind kind, DateTimeOffset? at, string? name, string text, int images = 0, List<InspectEntry>? into = null)
    {
        long counted = text.Length - images * "[image]".Length + images * (long)ImageChars;
        if (kind == EntryKind.ToolResult) counted = Math.Min(counted, OutputLimit + images * (long)ImageChars);
        (into ?? Entries).Add(new InspectEntry(kind, at, name, text.Length, Math.Max(0, counted), Keep(text)));
    }

    private static int Images(string text)
    {
        int n = 0;
        for (int i = text.IndexOf("[image]", StringComparison.Ordinal); i >= 0; i = text.IndexOf("[image]", i + 7, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string Keep(string text) => text.Length <= KeptText ? text : text[..KeptText] + $"\n\n… {text.Length - KeptText:N0} more characters";

    /// <summary>The MCP server a tool's name says it comes from, or built-in.</summary>
    internal static string GroupOf(string tool)
    {
        if (!tool.StartsWith("mcp__", StringComparison.Ordinal)) return "built-in";
        int end = tool.IndexOf("__", 5, StringComparison.Ordinal);
        return end > 5 ? tool[5..end] : tool[5..];
    }

    private static string Server(string space) => space.StartsWith("mcp__", StringComparison.Ordinal) ? space[5..].TrimEnd('_') : space;

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    private static IEnumerable<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : [];

    private static long Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static DateTimeOffset? Time(string? iso) => DateTimeOffset.TryParse(iso, out var at) ? at : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
