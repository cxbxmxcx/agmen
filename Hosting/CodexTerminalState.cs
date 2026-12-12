namespace Agmen.Hosting;

/// <summary>
/// Codex announces its state in the terminal as OSC 7501, for example
/// <c>ESC ] 7501 ; state=blocked:app=codex:kind=permission BEL</c>. The states are idle (at
/// the prompt), working, blocked (an approval or a question waits on the user), done (a turn
/// ended) and clear (Codex is leaving). The session file says nothing about approvals, so this is
/// the only way to see one.
/// </summary>
public static class CodexTerminalState
{
    private const string Start = "\x1b]7501;";
    /// <summary>An announcement is short; anything longer that never ends isn't one.</summary>
    private const int MaxLength = 256;

    /// <summary>
    /// The status of the last complete announcement in <paramref name="text"/>: "busy", "waiting"
    /// or "idle", "" when Codex cleared its state, or null when there is none. An announcement cut
    /// off at the end goes into <paramref name="carry"/>, to go in front of the next output.
    /// </summary>
    public static string? Read(string text, out string carry)
    {
        string? last = null;
        carry = "";
        int i = 0;
        while ((i = text.IndexOf(Start, i, StringComparison.Ordinal)) >= 0)
        {
            int body = i + Start.Length;
            int end = text.IndexOfAny(new[] { '\x07', '\x1b' }, body);
            if (end < 0)
            {
                if (text.Length - i <= MaxLength) carry = text[i..];
                return last;
            }
            last = Status(text[body..end]) ?? last;
            i = end;
        }
        // The start of an announcement may itself be cut off.
        for (int n = Math.Min(Start.Length - 1, text.Length); n > 0; n--)
            if (text.EndsWith(Start[..n], StringComparison.Ordinal))
            {
                carry = Start[..n];
                break;
            }
        return last;
    }

    /// <summary>"state=working:app=codex" → "busy"; unknown states → null.</summary>
    public static string? Status(string body)
    {
        string? state = null;
        foreach (var part in body.Split(':'))
            if (part.StartsWith("state=", StringComparison.Ordinal)) state = part[6..];
        return state switch
        {
            "working" => "busy",
            "blocked" => "waiting",
            "idle" or "done" => "idle",
            "clear" => "",
            _ => null,
        };
    }
}
