using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agmen.Agents;

/// <summary>
/// How much of a conversation Claude Code keeps before it compacts it: the number its own
/// /context counts against. Its records don't say, so this follows its documentation
/// (https://code.claude.com/docs/en/model-config, "Context window and auto-compaction"): the
/// model's window, and within it the auto-compact window, which the user can set.
/// </summary>
internal static partial class ClaudeContext
{
    private const long Small = 200_000, Large = 1_000_000, Auto = 400_000;

    [GeneratedRegex(@"(fable|mythos|opus|sonnet|haiku)-(\d{1,2})(?:-(\d{1,2}))?(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex ModelName();

    [GeneratedRegex(@"-20\d{6}$")]
    private static partial Regex ModelDate();

    /// <summary>The window of a session on this model and version of Claude Code, whose context holds <paramref name="used"/> tokens.</summary>
    public static long Window(string? model, string? version, long used) =>
        Window(model, version, used, Settings(), Environment.GetEnvironmentVariable);

    internal static long Window(string? model, string? version, long used, JsonObject? settings, Func<string, string?> environment)
    {
        string? Variable(string name) =>
            settings?["env"] is JsonObject env && env[name] is JsonValue v ? v.ToString() : environment(name);

        // A version it can't read is taken as a current one.
        bool Since(int build) => !Version.TryParse(version, out var v) || v >= new Version(2, 1, build);

        var name = ModelName().Match(model ?? "");
        int major = name.Success ? int.Parse(name.Groups[2].Value) : 0;
        int minor = name.Groups[3].Success ? int.Parse(name.Groups[3].Value) : 0;
        bool native = name.Success && name.Groups[1].Value.ToLowerInvariant() switch
        {
            "sonnet" => major >= 5,
            "opus" => major >= 5 || (major, minor) is (4, >= 7),
            "haiku" => major >= 6 || (major, minor) is (5, >= 5),
            _ => true,   // Fable and Mythos
        };
        bool large = native || model?.Contains("[1m]", StringComparison.OrdinalIgnoreCase) == true || !name.Success && Since(323);
        long window = large && Variable("CLAUDE_CODE_DISABLE_1M_CONTEXT") is not ("1" or "true") ? Large : Small;

        long compact = Tokens(Variable("CLAUDE_CODE_AUTO_COMPACT_WINDOW"))
            ?? Saved((settings?["modelSettings"] as JsonObject)?[ModelDate().Replace(model ?? "", "")] as JsonObject)
            ?? Saved(settings)
            ?? (native && Since(334) ? Auto : window);
        compact = Math.Min(Math.Max(compact, 100_000), window);

        // A conversation past that has a larger one: an older model's 1M variant, whose name the
        // records leave out, or a window Claude Code raised for a conversation that was already long.
        return used > compact ? Large : compact;
    }

    private static long? Saved(JsonObject? settings) =>
        settings?["autoCompactWindow"] is JsonValue v ? Tokens(v.ToString()) : null;

    /// <summary>200000, 500k or 1M. Null for "auto" and anything else that isn't a size.</summary>
    private static long? Tokens(string? text)
    {
        text = text?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text)) return null;
        long unit = text[^1] switch { 'k' => 1_000, 'm' => 1_000_000, _ => 1 };
        return long.TryParse(unit == 1 ? text : text[..^1], out var n) && n > 0 ? n * unit : null;
    }

    private static readonly string SettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
    private static readonly object Gate = new();
    private static DateTime _read;
    private static JsonObject? _settings;

    /// <summary>The user's Claude Code settings, read again when the file changes.</summary>
    private static JsonObject? Settings()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                var changed = File.GetLastWriteTimeUtc(SettingsPath);
                if (changed == _read) return _settings;
                using var stream = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                _settings = JsonNode.Parse(stream, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
                _read = changed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Claude Code is writing them: keep what was read and try again next time.
            }
            return _settings;
        }
    }
}
