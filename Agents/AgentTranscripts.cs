using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agmen.Orchestration;

namespace Agmen.Agents;

/// <summary>
/// Reads the recent conversation of a Codex or Antigravity session for read_session, from the
/// same files <see cref="AgentMonitor"/> follows: Codex's session file and Antigravity's
/// transcript.jsonl.
/// </summary>
public static class AgentTranscripts
{
    private static readonly Regex UserRequest = new(@"<USER_REQUEST>\s*(.*?)\s*</USER_REQUEST>", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>The latest prompts and replies, oldest first.</summary>
    public static List<TranscriptDigest.Message> Read(AgentKind agent, string path, int maxMessages)
    {
        var messages = new List<TranscriptDigest.Message>();
        var label = AgentProfiles.ShortName(agent).ToLowerInvariant();
        foreach (var line in TranscriptDigest.TailLines(path))
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) continue;
                switch (agent)
                {
                    case AgentKind.Codex: ReadCodex(r, messages, label); break;
                    case AgentKind.Antigravity: ReadAntigravity(r, messages, label); break;
                }
            }
        }
        return messages.TakeLast(Math.Clamp(maxMessages, 1, 20)).ToList();
    }

    /// <summary>
    /// The reply that ended a session's latest turn, or null when its records don't end with one:
    /// it isn't written yet, the user stopped the turn, or another has begun.
    /// </summary>
    public static string? LastReply(AgentKind agent, string path)
    {
        if (agent != AgentKind.Claude) return Read(agent, path, 1) is [{ Role: not "user" } last] ? last.Text : null;
        string? reply = null, id = null;
        foreach (var line in TranscriptDigest.TailLines(path))
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object || Str(r, "type") is not ("user" or "assistant") || Is(r, "isSidechain") || Is(r, "isMeta")) continue;
                // A prompt, a tool's result, a stopped turn or a tool call: what was said before it wasn't the end.
                if (Str(r, "type") == "user" || !r.TryGetProperty("message", out var message) || Str(message, "stop_reason") == "tool_use") reply = null;
                else if (TextOf(message) is { Length: > 0 } text)
                {
                    // One message can take several records, a block in each.
                    reply = reply is not null && Str(message, "id") == id ? reply + "\n" + text : text;
                    id = Str(message, "id");
                }
            }
        }
        return reply;

        static bool Is(JsonElement r, string name) => r.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private static void ReadCodex(JsonElement r, List<TranscriptDigest.Message> messages, string label)
    {
        if (Str(r, "type") != "response_item" || !r.TryGetProperty("payload", out var p) || Str(p, "type") != "message") return;
        var role = Str(p, "role");
        if (role is not ("user" or "assistant") || Str(p, "channel") == "analysis") return;
        var text = role == "user" ? CodexMessage.UserText(p) : TextOf(p);
        if (string.IsNullOrWhiteSpace(text)) return;
        messages.Add(new TranscriptDigest.Message(role == "user" ? "user" : label, Time(Str(r, "timestamp")), text.Trim()));
    }

    private static void ReadAntigravity(JsonElement r, List<TranscriptDigest.Message> messages, string label)
    {
        var content = Str(r, "content");
        if (string.IsNullOrWhiteSpace(content)) return;
        var at = Time(Str(r, "created_at"));
        switch (Str(r, "type"))
        {
            case "USER_INPUT":
                // The user's words sit in a <USER_REQUEST> block, followed by metadata Antigravity adds.
                var match = UserRequest.Match(content);
                messages.Add(new TranscriptDigest.Message("user", at, (match.Success ? match.Groups[1].Value : content).Trim()));
                break;
            case "PLANNER_RESPONSE":
                messages.Add(new TranscriptDigest.Message(label, at, content.Trim()));
                break;
        }
    }

    /// <summary>A message's text, whether its content is a string or a list of text parts.</summary>
    public static string? TextOf(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var c)) return null;
        if (c.ValueKind == JsonValueKind.String) return c.GetString();
        if (c.ValueKind != JsonValueKind.Array) return null;
        var sb = new StringBuilder();
        foreach (var part in c.EnumerateArray())
            if (Str(part, "text") is { Length: > 0 } text) sb.Append(text).Append('\n');
        return sb.Length == 0 ? null : sb.ToString().TrimEnd();
    }

    private static DateTimeOffset? Time(string? iso) => DateTimeOffset.TryParse(iso, out var at) ? at : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
