using Agmen.Agents;

namespace Agmen.Hosting;

/// <summary>
/// Whether an agent's input box is empty, read from the last rows of its terminal. Agmen holds
/// queued messages while the user may have something half-typed in a session's prompt, and a
/// keystroke alone can't tell: arrows, Backspace or a shortcut leave the prompt empty.
/// </summary>
internal static class PromptInput
{
    /// <summary>How far above the bottom rule the input box may start: a long draft wraps onto many rows.</summary>
    private const int TallestInput = 40;
    /// <summary>How many rows may follow the box: its status line, and the background agents Claude Code lists under it.</summary>
    private const int BelowBox = 12;

    /// <summary>
    /// True when the input box is empty, false when it holds text, and null when the screen isn't
    /// one Agmen knows how to read, such as a question or menu, or an agent other than Claude Code.
    /// </summary>
    internal static bool? IsEmpty(AgentKind agent, IReadOnlyList<string> rows)
    {
        if (agent != AgentKind.Claude) return null;

        // Claude Code draws its input box between two rules, near the bottom, with only its
        // status line, hints and background agents below:
        //   ────────────────
        //   > the text, continued on rows below
        //   ────────────────
        //     ⏵⏵ auto mode on (shift+tab to cycle)
        int end = rows.Count;
        while (end > 0 && string.IsNullOrWhiteSpace(rows[end - 1])) end--;
        int bottom = -1;
        for (int i = end - 1; i >= Math.Max(0, end - BelowBox); i--)
            if (IsRule(rows[i])) { bottom = i; break; }
        if (bottom < 0) return null;
        int top = -1;
        for (int i = bottom - 1; i >= Math.Max(0, bottom - 1 - TallestInput); i--)
            if (IsRule(rows[i])) { top = i; break; }
        if (top < 0 || top == bottom - 1) return null;

        var first = rows[top + 1];
        if (first.Length == 0 || first[0] is not ('>' or '❯')) return null;
        for (int i = top + 1; i < bottom; i++)
        {
            var text = i == top + 1 ? first[1..] : rows[i];
            if (!string.IsNullOrWhiteSpace(text)) return false;   // also covers the no-break space after ">"
        }
        return true;
    }

    /// <summary>
    /// Whether what a terminal sends to the agent for the user holds text, and not only keys such as
    /// arrows, mouse reports and answers to what the agent asked the terminal. Text comes as itself or,
    /// in the mode Codex uses, as Windows key records: ESC [ key ; scan ; character ; down ; modifiers ; count _
    /// </summary>
    internal static bool HoldsText(ReadOnlySpan<char> sent)
    {
        for (int i = 0; i < sent.Length; i++)
        {
            if (sent[i] != '\x1b')
            {
                if (IsText(sent[i])) return true;
                continue;
            }
            if (++i == sent.Length) return false;
            if (sent[i] == '[')
            {
                int start = ++i;
                while (i < sent.Length && sent[i] is < '@' or > '~') i++;
                if (i >= sent.Length) return false;
                if (sent[i] == '_' && IsTextKey(sent[start..i].ToString())) return true;
                if (sent[i] == 'M' && i == start) i += 3;   // a mouse report of the old kind: three more characters
            }
            else if (sent[i] is ']' or 'P' or '_' or '^' or 'X')   // an answer, up to BEL or ESC \
                while (++i < sent.Length && sent[i] != '\a' && !(sent[i] == '\\' && sent[i - 1] == '\x1b')) { }
            else if (sent[i] == 'O') i++;
            // Anything else is a key pressed with Alt.
        }
        return false;
    }

    private static bool IsTextKey(string record)
    {
        var fields = record.Split(';');
        return fields.Length > 3 && fields[3] == "1" && int.TryParse(fields[2], out int character) && IsText((char)character);
    }

    private static bool IsText(char c) => c >= ' ' && c != '\x7f';

    /// <summary>A rule across the terminal. A named session's name sits in the top one: "──── name ─".</summary>
    private static bool IsRule(string row)
    {
        var t = row.TrimEnd();
        return t.Length >= 10 && t.StartsWith(new string('─', 10), StringComparison.Ordinal) && t[^1] == '─';
    }
}
