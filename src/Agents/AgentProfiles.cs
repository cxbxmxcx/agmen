using System.IO;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace Agmen.Agents;

/// <summary>The agent CLIs Agmen can run in a tab.</summary>
public enum AgentKind { Claude, Codex, Antigravity }

/// <summary>What Agmen knows about each agent CLI: its names, its colors, and where it is installed.</summary>
public static class AgentProfiles
{
    public static readonly AgentKind[] All = { AgentKind.Claude, AgentKind.Codex, AgentKind.Antigravity };

    /// <summary>The name of an agent that earlier versions ran and this one doesn't, or null. Saved sessions and plugins can still name one.</summary>
    public static string? Retired(string? id) => id?.Trim().ToLowerInvariant() is "kimi" or "kimi code" or "kimi-code" ? "Kimi Code" : null;

    public static string DisplayName(AgentKind agent) => agent switch
    {
        AgentKind.Codex => "Codex",
        AgentKind.Antigravity => "Antigravity",
        _ => "Claude Code",
    };

    /// <summary>The display name after "a" or "an", for sentences such as "an Antigravity session".</summary>
    public static string WithArticle(AgentKind agent) =>
        (agent == AgentKind.Antigravity ? "an " : "a ") + DisplayName(agent);

    /// <summary>The label on a session's card.</summary>
    public static string ShortName(AgentKind agent) => agent switch
    {
        AgentKind.Codex => "Codex",
        AgentKind.Antigravity => "agy",
        _ => "Claude",
    };

    /// <summary>The name used in tool arguments and in saved tabs.</summary>
    public static string Id(AgentKind agent) => agent switch
    {
        AgentKind.Codex => "codex",
        AgentKind.Antigravity => "antigravity",
        _ => "claude",
    };

    public static AgentKind? Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "claude" or "claude code" or "claude-code" => AgentKind.Claude,
        "codex" or "openai codex" => AgentKind.Codex,
        "antigravity" or "agy" or "google" or "gemini" => AgentKind.Antigravity,
        _ => null,
    };

    /// <summary>The agent a saved session ran: none saved means Claude Code, and null an agent this version doesn't run.</summary>
    public static AgentKind? OfSaved(string? id) => id is null ? AgentKind.Claude : Parse(id);

    private static readonly Brush ClaudeBrush = Frozen(0xE2, 0x88, 0x5C);
    private static readonly Brush CodexBrush = Frozen(0xD0, 0xD0, 0xDA);
    private static readonly Brush AntigravityBrush = Frozen(0x33, 0xC4, 0xB8);

    /// <summary>The badge color, kept away from the four color codes so an agent never reads as a status.</summary>
    public static Brush BadgeBrush(AgentKind agent) => agent switch
    {
        AgentKind.Codex => CodexBrush,
        AgentKind.Antigravity => AntigravityBrush,
        _ => ClaudeBrush,
    };

    public static bool IsInstalled(AgentKind agent) => AgentCommand.Find(agent) is not null;

    /// <summary>The folder Claude Code keeps its settings and conversations in.</summary>
    public static string ClaudeHome => Folder("CLAUDE_CONFIG_DIR") ?? Path.Combine(UserHome, ".claude");

    /// <summary>Claude Code's conversations, in a folder for each project.</summary>
    public static string ClaudeProjects => Path.Combine(ClaudeHome, "projects");

    /// <summary>Where Claude Code records the user's MCP servers and trusted folders: beside its folder, or in it once the user has moved that.</summary>
    public static string ClaudeJson => Path.Combine(Folder("CLAUDE_CONFIG_DIR") ?? UserHome, ".claude.json");

    /// <summary>The folder Codex keeps its settings and conversations in.</summary>
    public static string CodexHome => Folder("CODEX_HOME") ?? Path.Combine(UserHome, ".codex");

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string? Folder(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder ? folder : null;

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
