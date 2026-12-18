using System.IO;
using System.Text;
using Agmen.Agents;
using Agmen.Inspect;

namespace Agmen.Tests;

/// <summary>The inspector reads each agent's transcript into the same picture.</summary>
internal static class InspectChecks
{
    public static void Run()
    {
        Claude();
        Codex();
        Kimi();
        Antigravity();
        Files();
        Shelved();
    }

    private static SessionInspection Lines(AgentKind agent, params string[] lines)
    {
        var s = new SessionInspection { Agent = agent };
        s.ReadLines(new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines))));
        return s.Done();
    }

    private static void Claude()
    {
        var big = new string('x', 150_000);
        var s = Lines(AgentKind.Claude,
            """{"type":"permission-mode","permissionMode":"auto","sessionId":"abc"}""",
            """{"type":"api-request-shape","version":"2.1.400","shape":{"system":[{"type":"text","text":"You are Claude Code."},{"type":"text","text":"Be brief."}],"tools":[{"name":"Bash","description":"Run a command\nmore"},{"name":"mcp__agmen__whoami","description":"Who am I"}]}}""",
            """{"type":"attachment","attachment":{"type":"deferred_tools_delta","addedNames":["WebSearch","Monitor"]},"rendered":[{"content":"<system-reminder>WebSearch, Monitor</system-reminder>"}]}""",
            """{"type":"attachment","attachment":{"type":"instructions","files":[{"path":"C:\\p\\CLAUDE.md","type":"Project","content":"rules"}]}}""",
            """{"type":"user","timestamp":"2026-12-18T10:00:00Z","message":{"role":"user","content":"Fix the bug"}}""",
            """{"type":"assistant","message":{"id":"m1","model":"claude-opus-5-5","content":[{"type":"thinking","thinking":"hmm"}],"usage":{"input_tokens":2,"cache_read_input_tokens":1000,"cache_creation_input_tokens":8,"output_tokens":5}}}""",
            """{"type":"assistant","message":{"id":"m1","model":"claude-opus-5-5","content":[{"type":"tool_use","name":"Bash","input":{"command":"ls"}}],"usage":{"input_tokens":2,"cache_read_input_tokens":1000,"cache_creation_input_tokens":8,"output_tokens":5}}}""",
            $$$"""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"{{{big}}}"}]}}""",
            """{"type":"assistant","isSidechain":true,"message":{"id":"sub","content":[{"type":"text","text":"a subagent's"}],"usage":{"input_tokens":9999}}}""",
            """{"type":"system","subtype":"compact_boundary"}""",
            """{"type":"user","isCompactSummary":true,"message":{"role":"user","content":"Earlier we fixed things."}}""",
            """{"type":"assistant","message":{"id":"m2","content":[{"type":"text","text":"Done."}],"usage":{"input_tokens":1,"cache_read_input_tokens":3000,"output_tokens":7}}}""",
            """{"type":"cost-state","totalCostUSD":1.25}""");
        Check(s.SystemPrompt == "You are Claude Code.\n\nBe brief." && s.Mode == "auto" && s.Version == "2.1.400" && s.Model == "claude-opus-5-5" && s.CostUsd == 1.25, "Claude: the settings and system prompt are read");
        Check(s.Tools.Count == 2 && s.Tools.Single(t => t.Name == "mcp__agmen__whoami").Group == "agmen" && s.Tools.Single(t => t.Name == "Bash").Description == "Run a command", "Claude: the tools sent, by server");
        Check(s.Deferred.SetEquals(["WebSearch", "Monitor"]) && s.LoadedFiles.Contains(@"C:\p\CLAUDE.md"), "Claude: deferred tools and loaded files");
        Check(s.Usage.Count == 2 && s.Usage[0].Context == 1010 && s.ContextNow == 3001, "Claude: one usage per message, from all its input");
        Check(!s.Entries.Any(e => e.Text.Contains("subagent")) && s.Turns == 1, "Claude: a subagent's records aren't the session's");
        var result = s.Entries.Single(e => e.Kind == EntryKind.ToolResult);
        Check(result.Chars == 150_000 && result.Counted == 100_000 && result.Text.Length < 30_000, "Claude: a long result is kept short and counted as the model sees it");
        Check(s.Compactions == 1 && s.Entries[s.InContextFrom].Kind == EntryKind.Summary && s.Entries.Skip(s.InContextFrom).All(e => e.Kind != EntryKind.ToolResult), "Claude: only what follows a compaction is in the context");
        var parts = s.Breakdown();
        Check(parts.Count == 8 && Math.Abs(parts.Sum(p => p.Tokens) - 3001) <= 8 && parts.Single(p => p.Name == "Tool results").Tokens == 0, "Claude: the parts add up to the agent's count");
        Check(s.ToolCalls().Single() is ("Bash", 1, 150_000), "Claude: tool calls are counted with what they returned");
    }

    private static void Codex()
    {
        var image = "data:image/png;base64," + new string('A', 90_000);
        var s = Lines(AgentKind.Codex,
            """{"timestamp":"2026-12-18T10:00:00Z","type":"session_meta","payload":{"id":"c1","cli_version":"0.180.0","base_instructions":{"text":"You are Codex."}}}""",
            """{"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"You are inside Agmen."}]}}""",
            """{"type":"turn_context","payload":{"model":"gpt-6","effort":"high","approval_policy":"never","sandbox_policy":{"type":"workspace-write"}}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>cwd</environment_context>"}]}}""",
            """{"type":"event_msg","payload":{"type":"task_started"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Look at this"}]}}""",
            """{"type":"response_item","payload":{"type":"additional_tools","tools":[{"type":"namespace","name":"functions","tools":[{"type":"custom","name":"exec","description":"Run code"}]},{"type":"namespace","name":"mcp__agmen__","tools":[{"name":"whoami","description":"Who"}]}]}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"exec","arguments":"{}"}}""",
            $$$"""{"type":"response_item","payload":{"type":"function_call_output","output":[{"type":"input_text","text":"{{{new string('t', 50_000)}}}"},{"type":"input_image","image_url":"{{{image}}}"}]}}""",
            """{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":500},"last_token_usage":{"input_tokens":400,"output_tokens":100},"model_context_window":258000}}}""",
            """{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":500},"last_token_usage":{"input_tokens":400,"output_tokens":100},"model_context_window":258000}}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Seen."}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"later instructions"}]}}""",
            """{"type":"compacted","payload":{"message":"","replacement_history":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Look at this"}]},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Summary so far"}]}]}}""");
        Check(s.SystemPrompt!.StartsWith("You are Codex.") && s.SystemPrompt.Contains("You are inside Agmen.") && !s.SystemPrompt.Contains("later instructions"), "Codex: its instructions and the opening developer messages make the system prompt");
        Check(s is { Model: "gpt-6", Effort: "high", Mode: "sandbox workspace-write, approvals never", SessionId: "c1", Turns: 1, ContextWindow: 258000 }, "Codex: its settings");
        Check(s.Usage.Count == 1 && s.ContextNow == 400, "Codex: a count reported twice is one request");
        Check(s.Tools.Select(t => (t.Name, t.Group)).SequenceEqual([("exec", "built-in"), ("whoami", "agmen")]), "Codex: tools in namespaces, by server");
        var output = s.Entries.Single(e => e.Kind == EntryKind.ToolResult);
        Check(output.Counted == 40_000 + SessionInspection.ImageChars && !output.Text.Contains("AAAA"), "Codex: an image counts once and output is cut where Codex cuts it");
        Check(s.Entries.Any(e => e.Kind == EntryKind.Added && e.Name == "environment_context") && s.Entries.Any(e => e is { Kind: EntryKind.Added, Name: "developer instructions" }), "Codex: what it adds to the conversation is told apart");
        var kept = s.Entries.Skip(s.InContextFrom).ToList();
        Check(s.Compactions == 1 && kept.Count == 2 && kept[1].Text == "Summary so far", "Codex: after a compaction, the context is what replaced it");
    }

    private static void Kimi()
    {
        var newer = Lines(AgentKind.Kimi,
            """{"type":"profile.bind","agentId":"main","modelAlias":"kimi-code/k3","thinkingEffort":"high","systemPrompt":"You are Kimi."}""",
            """{"type":"permission.set_mode","agentId":"main","mode":"manual"}""",
            """{"type":"llm.tools_snapshot","agentId":"main","tools":[{"name":"Read","description":"Read a file"},{"name":"mcp__vidiq__search","description":"Search"}]}""",
            """{"type":"mcp.server_failed","agentId":"main","serverName":"lucy","error":"Connection closed\nstack"}""",
            """{"type":"turn.prompt","agentId":"main","input":[]}""",
            """{"type":"context.append_message","agentId":"main","time":1793464227358,"message":{"role":"user","content":[{"type":"text","text":"Hello"}]}}""",
            """{"type":"context.append_loop_event","agentId":"main","event":{"type":"content.part","part":{"type":"think","think":"pondering"}}}""",
            """{"type":"context.append_loop_event","agentId":"main","event":{"type":"tool.call","name":"Read","args":{"path":"a"}}}""",
            """{"type":"context.append_loop_event","agentId":"main","event":{"type":"tool.result","result":{"output":"contents"}}}""",
            """{"type":"context.append_loop_event","agentId":"main","event":{"type":"content.part","part":{"type":"text","text":"Hi"}}}""",
            """{"type":"context.append_message","agentId":"helper","message":{"role":"user","content":[{"type":"text","text":"a subagent's"}]}}""",
            """{"type":"usage.record","agentId":"main","usage":{"inputOther":100,"output":5,"inputCacheRead":900,"inputCacheCreation":0}}""");
        Check(newer is { SystemPrompt: "You are Kimi.", Model: "kimi-code/k3", Effort: "high", Mode: "manual", Turns: 1, ContextNow: 1000 }, "Kimi: settings, turns and usage");
        Check(newer.Tools.Count == 2 && newer.Tools[1].Group == "vidiq" && newer.FailedServers.Single() == ("lucy", "Connection closed"), "Kimi: tools, and a server that failed");
        Check(newer.Entries.Select(e => e.Kind).SequenceEqual([EntryKind.User, EntryKind.Thinking, EntryKind.ToolCall, EntryKind.ToolResult, EntryKind.Assistant]), "Kimi: the context as the newer versions record it");
        var older = Lines(AgentKind.Kimi,
            """{"type":"agent.message.appended","message":{"message":{"role":"user","content":[{"type":"text","text":"Hello"}]}}}""",
            """{"type":"context.append_loop_event","agentId":"main","event":{"type":"content.part","part":{"type":"text","text":"Hi"}}}""",
            """{"type":"agent.message.appended","message":{"message":{"role":"assistant","content":[{"type":"text","text":"Hi"}],"toolCalls":[{"name":"Read","arguments":"{}"}]}}}""",
            """{"type":"agent.message.appended","message":{"message":{"role":"tool","content":[{"type":"text","text":"contents"}]}}}""");
        Check(older.Entries.Select(e => e.Kind).SequenceEqual([EntryKind.User, EntryKind.Assistant, EntryKind.ToolCall, EntryKind.ToolResult]), "Kimi: older versions' whole messages, each once");
    }

    private static void Antigravity()
    {
        var s = Lines(AgentKind.Antigravity,
            """{"type":"USER_INPUT","created_at":"2026-12-15T16:27:07Z","content":"<USER_REQUEST>\nReview it\n</USER_REQUEST>\n<ADDITIONAL_METADATA>time</ADDITIONAL_METADATA>"}""",
            """{"type":"PLANNER_RESPONSE","model":"gemini-4","input_tokens":3000,"cache_read_tokens":5000,"output_tokens":40,"thinking":"plan","tool_calls":[{"name":"read_file","args":{"path":"a"}}]}""",
            """{"type":"GENERIC","content":"file text"}""",
            """{"type":"PLANNER_RESPONSE","model":"gemini-4","input_tokens":100,"cache_read_tokens":8000,"output_tokens":20,"content":"It's fine."}""");
        s.Tools.Add(new InspectTool("search", "elevenlabs", 400_000, ""));
        Check(s is { Model: "gemini-4", Turns: 1, ContextNow: 8100 } && s.Usage.Count == 2, "Antigravity: its input counts with what it read from the cache");
        Check(s.Entries.Select(e => e.Kind).SequenceEqual([EntryKind.User, EntryKind.Added, EntryKind.Thinking, EntryKind.ToolCall, EntryKind.ToolResult, EntryKind.Assistant]) && s.Entries[0].Text == "Review it",
            "Antigravity: the user's words apart from what it adds");
        Check(!s.ToolsInContext && s.Breakdown().Single(p => p.Name == "Tool definitions").Chars == 0, "Antigravity: MCP tool definitions stay out of its context");
    }

    private static void Files()
    {
        var root = Path.Combine(Services.AppPaths.DataDir, "inspect-files");
        var home = Path.Combine(root, "home");
        var repo = Path.Combine(root, "repo");
        var folder = Path.Combine(repo, "src", "app");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        void Put(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put(Path.Combine(root, "CLAUDE.md"));
        Put(Path.Combine(root, "AGENTS.md"));
        Put(Path.Combine(repo, "CLAUDE.md"));
        Put(Path.Combine(folder, "CLAUDE.local.md"));
        Put(Path.Combine(home, ".claude", "CLAUDE.md"));
        Put(Path.Combine(home, ".claude", "projects", SessionInspection.ClaudeSlug(folder), "memory", "MEMORY.md"));
        Put(Path.Combine(home, ".claude", "projects", SessionInspection.ClaudeSlug(folder), "memory", "note.md"));
        Put(Path.Combine(repo, "AGENTS.md"));
        Put(Path.Combine(repo, "src", "AGENTS.md"));
        Put(Path.Combine(repo, "src", "AGENTS.override.md"));
        Put(Path.Combine(home, ".codex", "AGENTS.md"));
        Put(Path.Combine(home, ".gemini", "GEMINI.md"));
        Put(Path.Combine(folder, "GEMINI.md"));
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(repo, "CLAUDE.md") };
        var claude = SessionInspection.InstructionFiles(AgentKind.Claude, folder, loaded, home);
        Check(claude.Select(f => Path.GetRelativePath(root, f.Path)).SequenceEqual([@"home\.claude\CLAUDE.md", "CLAUDE.md", @"repo\CLAUDE.md", @"repo\src\app\CLAUDE.local.md",
            $@"home\.claude\projects\{SessionInspection.ClaudeSlug(folder)}\memory\MEMORY.md", $@"home\.claude\projects\{SessionInspection.ClaudeSlug(folder)}\memory\note.md"]),
            "Claude: its files from the drive down, yours, and its auto memory");
        Check(claude.Single(f => f.Path == Path.Combine(repo, "CLAUDE.md")).Loaded == true && claude[0].Loaded is null, "Claude: only a file the transcript names is marked loaded");
        var codex = SessionInspection.InstructionFiles(AgentKind.Codex, folder, null, home);
        Check(codex.Select(f => Path.GetRelativePath(root, f.Path)).SequenceEqual([@"home\.codex\AGENTS.md", @"repo\AGENTS.md", @"repo\src\AGENTS.override.md"]),
            "Codex: from the repository root down, an override in place of its folder's file");
        var agy = SessionInspection.InstructionFiles(AgentKind.Antigravity, folder, null, home);
        Check(agy.Select(f => Path.GetRelativePath(root, f.Path)).SequenceEqual([@"home\.gemini\GEMINI.md", @"repo\AGENTS.md", @"repo\src\AGENTS.md", @"repo\src\app\GEMINI.md"]), "Antigravity: GEMINI.md and AGENTS.md");
        Check(SessionInspection.ClaudeSlug(@"C:\AI-workspace\Agmen") == "C--AI-workspace-Agmen", "Claude's project folder name");
    }

    private static void Shelved()
    {
        Agmen.Flows.FlowFeature.Enabled = false;
        try
        {
            Check(!Mcp.McpTools.Allowed("tab", "set_workflow") && !Mcp.McpTools.Allowed("primary", "run_workflow") && Mcp.McpTools.Allowed("tab", "spawn_child"),
                "with workflows put away, sessions don't get their tools");
        }
        finally { Agmen.Flows.FlowFeature.Enabled = true; }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("Inspector check failed: " + what);
    }

    /// <summary>Print what the inspector reads from a real transcript, to compare with the agent's own view.</summary>
    public static void Print(string agentName, string transcript, string folder)
    {
        var agent = Enum.Parse<AgentKind>(agentName, ignoreCase: true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var s = SessionInspection.Read(agent, transcript, folder);
        Console.WriteLine($"read {s.TranscriptBytes / 1024:N0} KB in {watch.ElapsedMilliseconds} ms; problem: {s.Problem}");
        Console.WriteLine($"model {s.Model} effort {s.Effort} mode {s.Mode} version {s.Version} id {s.SessionId} started {s.Started} turns {s.Turns}");
        Console.WriteLine($"system prompt {s.SystemPrompt?.Length ?? 0:N0} chars; note {s.SystemPromptNote}");
        Console.WriteLine($"tools {s.Tools.Count} ({s.ToolsNote}); deferred {s.Deferred.Count}; failed {string.Join(", ", s.FailedServers.Select(f => f.Server))}");
        foreach (var g in s.Tools.GroupBy(t => t.Group).OrderByDescending(g => g.Sum(t => t.Chars)))
            Console.WriteLine($"   {g.Key}: {g.Count()} tools, ~{g.Sum(t => t.Chars) / 4:N0} tokens");
        Console.WriteLine($"skills {s.Skills?.Length ?? 0:N0} chars; loaded files {string.Join(", ", s.LoadedFiles)}");
        foreach (var f in s.Instructions) Console.WriteLine($"   {f.Kind}: {f.Path} {f.Chars:N0} loaded={f.Loaded}");
        Console.WriteLine($"entries {s.Entries.Count}, in context from {s.InContextFrom}, compactions {s.Compactions}, usage points {s.Usage.Count}, context now {s.ContextNow:N0}, window {s.ContextWindow:N0}, cost {s.CostUsd}");
        foreach (var k in Enum.GetValues<EntryKind>()) Console.WriteLine($"   {k}: {s.Entries.Count(e => e.Kind == k)}");
        foreach (var part in s.Breakdown()) Console.WriteLine($"   ~{part.Tokens,9:N0}  {part.Chars,11:N0} chars  {part.Name}");
        Console.WriteLine($"   ~{s.Breakdown().Sum(p => p.Tokens),9:N0}  estimated in all");
        foreach (var c in s.ToolCalls().Take(8)) Console.WriteLine($"   {c.Name}: {c.Calls} calls, {c.ResultChars:N0} chars back");
    }
}
