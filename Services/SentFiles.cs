using System.IO;
using System.Text;
using System.Text.Json;

namespace Agmen.Services;

/// <summary>A file a session sent to the user: where it is on this PC, and what the session said about it.</summary>
public sealed record SentFile(string Path, string Caption, long Size, DateTimeOffset? SentAt)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Collects the files a Claude Code session sent to the user, from its transcript. Claude's web,
/// desktop and phone apps show each one as a card; in a terminal it is a line of text at most, so
/// Agmen shows the cards itself. A file counts once the call that sent it has its result, which
/// names the files with their full paths.
/// </summary>
internal sealed class SentFileReader
{
    /// <summary>The newest files kept for a session.</summary>
    internal const int Most = 60;

    private static readonly byte[] SendFile = "\"SendUserFile\""u8.ToArray();
    private static readonly byte[] SendMessage = "\"SendUserMessage\""u8.ToArray();
    private static readonly byte[] ToolResult = "\"tool_result\""u8.ToArray();

    private readonly HashSet<string> _calls = new(StringComparer.Ordinal);

    /// <summary>The files sent so far, oldest first. A new list each time it changes; a file sent again moves to the end.</summary>
    internal IReadOnlyList<SentFile> Files { get; private set; } = [];

    internal void Reset()
    {
        _calls.Clear();
        Files = [];
    }

    /// <summary>Take one line of the transcript. Nearly all of them are passed over without being parsed.</summary>
    internal void Read(ReadOnlySpan<byte> line)
    {
        bool call = line.IndexOf(SendFile) >= 0 || line.IndexOf(SendMessage) >= 0;
        bool result = _calls.Count > 0 && line.IndexOf(ToolResult) >= 0;
        if (!call && !result) return;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(line));
            var root = doc.RootElement;
            // Only the conversation's own records: Claude Code also keeps copies of messages it sent
            // to its API, which hold the same calls and results without the files' details.
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") is not ("assistant" or "user") || !root.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object) continue;
                var type = Str(block, "type");
                if (type == "tool_use" && Str(block, "name") is "SendUserFile" or "SendUserMessage" && Str(block, "id") is { } id) _calls.Add(id);
                else if (type == "tool_result" && Str(block, "tool_use_id") is { } of && _calls.Remove(of)
                         && !(block.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True))
                    Add(root);
            }
        }
        catch (JsonException) { /* not a well-formed record */ }
    }

    private void Add(JsonElement root)
    {
        if (!root.TryGetProperty("toolUseResult", out var result) || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("attachments", out var attachments) || attachments.ValueKind != JsonValueKind.Array) return;
        var caption = Str(result, "caption") ?? "";
        DateTimeOffset? at = DateTimeOffset.TryParse(Str(root, "timestamp"), out var when) ? when : null;
        var files = Files.ToList();
        foreach (var attachment in attachments.EnumerateArray())
        {
            if (attachment.ValueKind != JsonValueKind.Object || Str(attachment, "path") is not { } path || !OnThisPc(path)) continue;
            long size = attachment.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : -1;
            files.RemoveAll(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            files.Add(new SentFile(path, caption, size, at));
        }
        if (files.Count > Most) files.RemoveRange(0, files.Count - Most);
        Files = files;
    }

    /// <summary>A full path on a drive. Never a network share: only looking at one signs in to it with the user's account.</summary>
    private static bool OnThisPc(string path) =>
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'
        && path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) < 0 && System.IO.Path.GetFileName(path).Length > 0;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
