using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agmen.Control;
using Agmen.Services;

namespace Agmen.Mcp;

/// <summary>
/// A small Model Context Protocol server over stdio: newline-delimited JSON-RPC 2.0. An agent
/// CLI starts it as <c>Agmen.exe --mcp</c>. It serves the tool list itself and relays every tool
/// call to the running Agmen over the control pipe, with its own process chain, so Agmen knows
/// which tab is calling. It holds no state beyond its role and exits when the CLI closes stdin.
/// It speaks the protocol both ways: with the initialize handshake, up to 2025-11-25, and without
/// one, as 2026-07-28 has it, where every request names its version.
/// </summary>
internal sealed class McpServer(TextWriter output, bool hosted, McpServer.Ask ask)
{
    /// <summary>One request to the running Agmen, answered within the time given.</summary>
    internal delegate Task<JsonObject> Ask(string tool, JsonObject args, TimeSpan timeout, CancellationToken token);

    /// <summary>The version without a handshake.</summary>
    private const string PerRequest = "2026-07-28";
    /// <summary>The versions that open with initialize, newest first.</summary>
    private static readonly string[] Handshake = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

    private const string Meta = "io.modelcontextprotocol/";

    private readonly object _writeGate = new();
    private readonly object _roleGate = new();
    /// <summary>"primary" or "tab", and what the workspace's plugin adds, once Agmen has said.</summary>
    private (string Role, McpTools.Features Features)? _known;
    /// <summary>The agent CLI as it introduced itself, and the version it speaks, for Agmen's log.</summary>
    private (JsonNode? Info, string? Protocol) _client;
    /// <summary>Tool calls under way, and how to stop waiting for each, by request id.</summary>
    private readonly List<Task> _inFlight = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _stops = new();

    public static int Run()
    {
        var ancestry = ProcessTree.Ancestry(Environment.ProcessId);
        bool hosted = ControlChannel.NearestHost(ancestry).HasValue;
        if (ProbeLog.Enabled && !hosted)
            ProbeLog.Write(new JsonObject
            {
                ["kind"] = "mcp-start",
                ["ancestry"] = string.Join(" <- ", ancestry.Select(n => $"{n.Pid} {n.Name}")),
            });

        var input = new StreamReader(Console.OpenStandardInput(), ControlChannel.Utf8);
        var output = new StreamWriter(Console.OpenStandardOutput(), ControlChannel.Utf8) { NewLine = "\n", AutoFlush = true };
        new McpServer(output, hosted, ControlChannel.CallHostAsync).Serve(input);
        return 0;
    }

    /// <summary>Answer every line of the input, until the CLI closes it.</summary>
    internal void Serve(TextReader input)
    {
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? message;
            try { message = JsonNode.Parse(line, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }); }
            catch (JsonException)
            {
                Send(Error(null, -32700, "Parse error"));
                continue;
            }
            if (message is JsonObject single) Take(single);
            else Send(Error(null, -32600, "Invalid request: send one JSON-RPC message on each line."));
        }

        // Let calls already under way answer, then exit.
        Task.WaitAll(_inFlight.ToArray(), TimeSpan.FromSeconds(5));
    }

    private void Take(JsonObject message)
    {
        var method = Str(message["method"]);
        var id = message["id"]?.DeepClone();
        var parameters = message["params"] as JsonObject ?? new JsonObject();
        if (id is null)
        {
            // A notification needs no answer. Only one matters here: the agent gave up on a call.
            if (method == "notifications/cancelled" && parameters["requestId"] is { } call
                && _stops.TryGetValue(call.ToJsonString(), out var stop)) stop.Cancel();
            return;
        }
        if (method is null)
        {
            // This server sends no requests of its own, so there is nothing to do with an answer.
            if (!message.ContainsKey("result") && !message.ContainsKey("error"))
                Send(Error(id, -32600, "Invalid request: it names no method."));
            return;
        }

        var meta = parameters["_meta"] as JsonObject;
        var version = Str(meta?[Meta + "protocolVersion"]);
        bool modern = version == PerRequest;
        if (version is not null && !modern && !Handshake.Contains(version))
        {
            Send(Error(id, -32022, "Unsupported protocol version", new JsonObject { ["supported"] = Versions(), ["requested"] = version }));
            return;
        }
        if (modern && meta![Meta + "clientCapabilities"] is not JsonObject || version is null && method == "server/discover")
        {
            Send(Error(id, -32602, $"Invalid params: _meta must hold {Meta}protocolVersion and {Meta}clientCapabilities."));
            return;
        }
        if (modern) _client = (meta![Meta + "clientInfo"]?.DeepClone(), PerRequest);

        switch (method)
        {
            case "initialize":
                var asked = Str(parameters["protocolVersion"]);
                _client = (parameters["clientInfo"]?.DeepClone(), asked is not null && Handshake.Contains(asked) ? asked : Handshake[0]);
                Send(Result(id, new JsonObject
                {
                    ["protocolVersion"] = _client.Protocol,
                    ["capabilities"] = Capabilities(),
                    ["serverInfo"] = ServerInfo(),
                    ["instructions"] = Instructions(),
                }));
                if (ProbeLog.Enabled && !hosted)
                    ProbeLog.Write(new JsonObject { ["kind"] = "mcp-initialize", ["client"] = _client.Info?.DeepClone(), ["role"] = "none" });
                break;
            case "server/discover":
                Send(Result(id, Listing(new JsonObject
                {
                    ["supportedVersions"] = Versions(),
                    ["capabilities"] = Capabilities(),
                    ["instructions"] = Instructions(),
                })));
                break;
            case "ping" when !modern:
                Send(Result(id, new JsonObject()));
                break;
            case "tools/list":
                var (role, features) = Who();
                var tools = new JsonObject { ["tools"] = McpTools.Catalog(role, features) };
                Send(Result(id, modern ? Listing(tools) : tools));
                break;
            case "tools/call":
                var stopCall = _stops[id.ToJsonString()] = new CancellationTokenSource();
                _inFlight.RemoveAll(t => t.IsCompleted);
                _inFlight.Add(Task.Run(() => CallAsync(id, parameters, modern, stopCall.Token)));
                break;
            default:
                Send(Error(id, -32601, $"Method not found: {method}"));
                break;
        }
    }

    /// <summary>
    /// Which session this server serves. Antigravity reads the server from its global config, so
    /// it also starts in Antigravity's sessions outside Agmen; with no Agmen above it in the
    /// process tree it is "none" at once, and offers no tools. An Agmen too busy to say is asked
    /// again at the next request. Until it says, the session gets a tab's tools: its agent may
    /// never ask for the list again, and Agmen checks every call itself.
    /// </summary>
    private (string Role, McpTools.Features Features) Who()
    {
        if (!hosted) return ("none", McpTools.Features.None);
        lock (_roleGate)
        {
            if (_known is { } known) return known;
            try
            {
                var question = new JsonObject { ["client"] = _client.Info?.DeepClone(), ["protocol"] = _client.Protocol };
                var answer = ask("agmen:role", question, TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult();
                static bool Flag(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                switch (Str(answer["role"]))
                {
                    case "none": return ("none", McpTools.Features.None);
                    case { } role:
                        _known = (role, new(Flag(answer["plugin"]), Flag(answer["worktrees"]), Flag(answer["node"]), !Flag(answer["no_children"])));
                        return _known.Value;
                }
            }
            catch (Exception) { /* no answer in time */ }
            return ("tab", McpTools.Features.None);
        }
    }

    private string Instructions()
    {
        var (role, features) = Who();
        return McpTools.InstructionsFor(role, features);
    }

    private static JsonObject Capabilities() => new() { ["tools"] = new JsonObject { ["listChanged"] = false } };

    private static JsonArray Versions() => new(Handshake.Prepend(PerRequest).Select(v => (JsonNode)v).ToArray());

    private static JsonObject ServerInfo() => new()
    {
        ["name"] = "agmen",
        ["title"] = "Agmen",
        ["version"] = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0",
    };

    /// <summary>Carry out a tool call while further requests are read, and answer it unless the agent gave up on it.</summary>
    private async Task CallAsync(JsonNode id, JsonObject parameters, bool modern, CancellationToken stop)
    {
        var result = await ToolAsync(Str(parameters["name"]) ?? "", parameters["arguments"] as JsonObject ?? new JsonObject(), stop);
        _stops.TryRemove(id.ToJsonString(), out _);
        if (!stop.IsCancellationRequested) Send(Result(id, modern ? Complete(result) : result));
    }

    private async Task<JsonObject> ToolAsync(string name, JsonObject args, CancellationToken token)
    {
        static JsonObject Text(string text, bool isError) => new()
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = isError,
        };
        try
        {
            var (role, features) = Who();
            if (!McpTools.Allowed(role, name, features)) return Text(McpTools.Refusal(role, name), isError: true);
            // Checking out a large repository takes a while.
            var answer = await ask(name, args, name == "create_worktree" ? TimeSpan.FromMinutes(6) : TimeSpan.FromSeconds(90), token);
            bool ok = answer["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
            return Text(Str(answer["text"]) ?? "", isError: !ok);
        }
        catch (TimeoutException)
        {
            return Text("Agmen is busy and didn't take the call. Try again in a moment.", isError: true);
        }
        catch (OperationCanceledException)
        {
            return Text("Agmen took too long to answer. It may still carry this out, so check before you repeat it.", isError: true);
        }
        catch (Exception ex)
        {
            return Text($"Couldn't reach Agmen: {ex.Message}", isError: true);
        }
    }

    /// <summary>Without a handshake, every result says that it is complete and who sent it.</summary>
    private static JsonObject Complete(JsonObject result)
    {
        result["resultType"] = "complete";
        result["_meta"] = new JsonObject { [Meta + "serverInfo"] = ServerInfo() };
        return result;
    }

    /// <summary>A result the agent could keep. This one holds for one session, so it may not.</summary>
    private static JsonObject Listing(JsonObject result)
    {
        result["ttlMs"] = 0;
        result["cacheScope"] = "private";
        return Complete(result);
    }

    private static JsonObject Result(JsonNode id, JsonObject result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        return new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = error };
    }

    private void Send(JsonObject message)
    {
        var text = message.ToJsonString(ControlChannel.Json);
        lock (_writeGate) output.WriteLine(text);
    }

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
