using Agmen.Agents;
using Agmen.Hosting;

namespace Agmen.Tests;

/// <summary>
/// Reading whether an agent's input box is empty from the last rows of its terminal, as UI
/// Automation returns them. Only a box seen to be empty lets a held message go; anything Agmen
/// can't read keeps it held.
/// </summary>
internal static class PromptInputChecks
{
    private static readonly string Rule = new('─', 70);
    private const string Nbsp = " ";

    internal static void Run()
    {
        Expect(true, "an empty box", Box(">" + Nbsp + "   "), "  ⏵⏵ auto mode on (shift+tab to cycle)", "");
        Expect(true, "an empty box with the newer prompt glyph", Box("❯" + Nbsp));
        Expect(true, "an empty box with the session's name in its top rule",
            new string('─', 80) + " comedy-studio ─" + new string(' ', 6), ">" + Nbsp + "  ", Rule, "  ⏵⏵ auto mode on");
        Expect(false, "a draft under a named rule", new string('─', 80) + " comedy-studio ─", ">" + Nbsp + "hello", Rule);
        Expect(true, "an empty box after a background task's line",
            "✻ Baked for 8s · done 10:47 AM · 1 monitor still running", "", Box(">" + Nbsp), "  ⏵⏵ auto mode on · 1 monitor");
        Expect(false, "a half-typed message", Box(">" + Nbsp + "fix the build"), "  ⏵⏵ auto mode on");
        Expect(false, "a draft on several rows", Box(">" + Nbsp + "first line", "  second line"));
        Expect(false, "text on a later row of the box only", Box(">" + Nbsp, "  pasted text"));
        Expect(null, "a question Claude asks",
            "  3. Go, but fewer takes", "  4. Type something.", Rule, "  5. Chat about this", "", "Enter to select · ↑/↓ to navigate · Esc to cancel");
        Expect(null, "Codex's update menu", "  Update available", "", "> 1. Update now", "  2. Skip", "", "  enter continue · esc skip");
        Expect(true, "an empty box above the background agents Claude lists",
            Box(">" + Nbsp), "  ⏵⏵ auto mode on (shift+tab to cycle)", "", "  ● main",
            "  ◯ general-purpose  Editing the storyboard", "  ◯ general-purpose  Generating first frames", "  ◯ Explore  Reading the notes");
        Expect(false, "a long draft above the background agents", Box(">" + Nbsp + "so far,", "  and on", "  and on"),
            "  ⏵⏵ auto mode on", "", "  ● main", "  ◯ general-purpose  Editing");
        Expect(null, "an empty box scrolled far up, under later output",
            [Box(">" + Nbsp), .. Enumerable.Range(1, 14).Select(n => $"output line {n}")]);
        Expect(null, "a bash-mode prompt", Box("!" + Nbsp));
        Expect(null, "nothing on the screen");

        var empty = Box(">" + Nbsp).Split('\n');
        foreach (var agent in new[] { AgentKind.Codex, AgentKind.Kimi, AgentKind.Antigravity })
            Check(PromptInput.IsEmpty(agent, empty) is null, $"{agent}'s screen isn't read as Claude Code's");
    }

    private static string Box(params string[] input) => string.Join("\n", [Rule, .. input, Rule]);

    private static void Expect(bool? expected, string what, params string[] rows)
    {
        var lines = string.Join("\n", rows).Split('\n');
        var actual = PromptInput.IsEmpty(AgentKind.Claude, lines);
        Check(actual == expected, $"{what}: expected {expected?.ToString() ?? "unreadable"}, got {actual?.ToString() ?? "unreadable"}");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Prompt input check failed: {what}.");
    }
}
