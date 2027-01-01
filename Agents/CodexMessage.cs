using System.Text.Json;
using System.Text.RegularExpressions;

namespace Agmen.Agents;

/// <summary>A piece of a Codex user message: what the user wrote, or context Codex added, under the name in <paramref name="Added"/>.</summary>
internal readonly record struct CodexPiece(string? Added, string Text, bool Image = false);

/// <summary>
/// Takes a user message from a Codex session file apart. Codex puts context of its own into the
/// conversation as user messages, each in a tag of its own, and a picture the user adds comes as
/// its opening tag, the picture and its closing tag, before the words that go with it.
/// </summary>
internal static class CodexMessage
{
    // Only the names Codex uses, since people write prompts with tags of their own.
    private static readonly Regex Context = new(
        @"\G\s*<(environment_context|environments_instructions|codex_internal_context|permissions instructions|collaboration_mode|skill"
        + "|skills_instructions|plugins_instructions|recommended_plugins|apps_instructions|subagent_notification|agent_message_board_notification"
        + "|turn_aborted|context_window_reminder|context_window_guidance|budget_reminder|current_time_reminder|image_resize_notice|model_switch"
        + @"|multi_agent_mode|multi_agent_role|persistent_mode)(?:\s[^>]*)?>[\s\S]*?(?:</\1>|$)", RegexOptions.Compiled);
    private static readonly Regex ImageTag = new(@"^\s*(?:</image>|<image\b[^>]*?(?:\bpath=""(?<path>[^""]*)""[^>]*)?>)\s*$", RegexOptions.Compiled);
    private const string ProjectInstructions = "# AGENTS.md instructions for ";

    internal static IEnumerable<CodexPiece> Split(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content)) yield break;
        if (content.ValueKind == JsonValueKind.String)
        {
            foreach (var piece in Split(content.GetString()!)) yield return piece;
            yield break;
        }
        if (content.ValueKind != JsonValueKind.Array) yield break;
        string? picture = null;
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object) continue;
            if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
            {
                var text = t.GetString()!;
                if (ImageTag.Match(text) is { Success: true } tag) picture = tag.Groups["path"] is { Success: true, Length: > 0 } path ? path.Value : null;
                else foreach (var piece in Split(text)) yield return piece;
                continue;
            }
            var placeholder = PortableTranscript.Attachment(part.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null);
            if (placeholder is null) continue;
            bool image = placeholder == "[image]";
            yield return new CodexPiece(null, image && picture is not null ? $"[image: {picture}]" : placeholder, image);
            picture = null;
        }
    }

    private static IEnumerable<CodexPiece> Split(string text)
    {
        if (text.StartsWith(ProjectInstructions, StringComparison.Ordinal))
        {
            yield return new CodexPiece("AGENTS.md", text);
            yield break;
        }
        int end = 0;
        for (var tag = Context.Match(text); tag.Success; tag = tag.NextMatch())
        {
            yield return new CodexPiece(tag.Groups[1].Value, tag.Value.Trim());
            end = tag.Index + tag.Length;
        }
        if (!string.IsNullOrWhiteSpace(text[end..])) yield return new CodexPiece(null, text[end..]);
    }

    /// <summary>What the user wrote, one piece to a line; empty when the message is all Codex's.</summary>
    internal static string UserText(JsonElement message) =>
        string.Join("\n", Split(message).Where(p => p.Added is null).Select(p => p.Text.Trim()));
}
