namespace Agmen.Hosting;

/// <summary>
/// Codex announces its state in the terminal as OSC 7501, for example
/// <c>ESC ] 7501 ; state=blocked:app=codex:kind=permission BEL</c>. The states are idle (at
/// the prompt), working, blocked (an approval or a question waits on the user), done and error (a
/// turn ended) and clear. The session file says nothing about approvals, so this is the only way
/// to see one. A question Codex asks as it starts, such as whether to trust the folder or a hook,
/// is announced and cleared under an id of its own, and leaves the session's state as it was.
/// One of these follows one run of Codex.
/// </summary>
public sealed class CodexTerminalState
{
    private const string Start = "\x1b]7501;";
    /// <summary>An announcement is short; anything longer that never ends isn't one.</summary>
    private const int MaxLength = 256;
    /// <summary>The id of Codex's question whether to trust the folder.</summary>
    private const string TrustId = "startup/trust";

    /// <summary>What Codex has announced and not cleared, by id; its own state is under "".</summary>
    private readonly Dictionary<string, string> _records = new(StringComparer.Ordinal);
    private string _carry = "";
    private volatile string? _status;
    private volatile bool _asksTrust;

    /// <summary>"busy", "waiting" or "idle"; null until Codex has announced something, and after it cleared everything.</summary>
    public string? Status => _status;

    /// <summary>What Codex waits for is whether the user trusts the folder.</summary>
    public bool AsksTrust => _asksTrust;

    /// <summary>Take in what Codex wrote next. An announcement may be cut anywhere between two pieces of output.</summary>
    public void Read(string output)
    {
        var text = _carry + output;
        _carry = "";
        int i = 0;
        while ((i = text.IndexOf(Start, i, StringComparison.Ordinal)) >= 0)
        {
            int body = i + Start.Length;
            int end = text.IndexOfAny(['\x07', '\x1b'], body);
            if (end < 0)
            {
                if (text.Length - i <= MaxLength) _carry = text[i..];
                return;
            }
            Apply(text[body..end]);
            i = end;
        }
        // The start of an announcement may itself be cut off.
        for (int n = Math.Min(Start.Length - 1, text.Length); n > 0; n--)
            if (text.EndsWith(Start[..n], StringComparison.Ordinal))
            {
                _carry = Start[..n];
                break;
            }
    }

    /// <summary>One announcement, such as "state=working:app=codex". One with a state Agmen doesn't know changes nothing.</summary>
    private void Apply(string body)
    {
        string state = "", id = "";
        foreach (var part in body.Split(':'))
            if (part.StartsWith("state=", StringComparison.Ordinal)) state = part[6..];
            else if (part.StartsWith("id=", StringComparison.Ordinal)) id = part[3..];
        switch (state)
        {
            case "working": _records[id] = "busy"; break;
            case "blocked": _records[id] = "waiting"; break;
            case "idle" or "done" or "error": _records[id] = "idle"; break;
            case "clear": _records.Remove(id); break;
            default: return;
        }
        _asksTrust = _records.GetValueOrDefault(TrustId) == "waiting";
        _status = _records.ContainsValue("waiting") ? "waiting" : _records.GetValueOrDefault("");
    }
}
