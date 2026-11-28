namespace Agmen.Hosting;

/// <summary>
/// What a card and the status bar say about work still going on for a session: its own turn,
/// the sessions under it, and a command it left running. Kept apart from the tab so the rules
/// can be checked without a terminal.
/// </summary>
public static class SessionActivity
{
    /// <summary>
    /// How long a message Agmen typed in may go without the session doing anything before the
    /// card says it wasn't sent. Longer than the wait and second Enter a long Codex message gets.
    /// </summary>
    public static readonly TimeSpan NotSentAfter = TimeSpan.FromSeconds(25);

    /// <summary>
    /// The session's own turn is over, so it is the user's turn and messages go in, but work it
    /// started is still going on: sessions under it, or a background command.
    /// </summary>
    public static bool IsBackground(bool atRest, bool backgroundCommand, int runningBelow) =>
        atRest && (backgroundCommand || runningBelow > 0);

    /// <summary>"2 working, 1 starting, 1 needs you", or empty when nothing goes on below.</summary>
    public static string Below(int working, int starting, int waiting)
    {
        var parts = new List<string>();
        if (working > 0) parts.Add($"{working} working");
        if (starting > 0) parts.Add($"{starting} starting");
        if (waiting > 0) parts.Add(waiting == 1 ? "1 needs you" : $"{waiting} need you");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// The card's activity line, such as "your turn · below: 2 working · background command",
    /// or empty when the session has nothing going on under it.
    /// </summary>
    public static string Describe(bool background, bool backgroundCommand, int working, int starting, int waiting)
    {
        var parts = new List<string>();
        var below = Below(working, starting, waiting);
        if (below.Length > 0) parts.Add("below: " + below);
        if (backgroundCommand) parts.Add("background command");
        if (parts.Count == 0) return "";
        return (background ? "your turn · " : "") + string.Join(" · ", parts);
    }

    /// <summary>
    /// What to do with a session's "your turn" alert this poll. It is held while work the session
    /// started goes on, and raised once that work is done; a new turn of the session drops it, as
    /// that turn will report for itself. Returns the alert to raise, if any, and whether one is held.
    /// </summary>
    public static (string? Alert, bool Held) YourTurn(string? alert, bool held, bool workGoesOn, bool busy, bool running, bool waiting)
    {
        if (alert == "finished" && workGoesOn) return (null, true);
        if (held && (busy || !running)) return (alert, false);
        if (alert is null && held && !waiting && !workGoesOn) return ("finished", false);
        return (alert, held);
    }

    /// <summary>
    /// A message typed in at <paramref name="typedAt"/> that the session hasn't acted on: no turn
    /// started, and nothing the session did since.
    /// </summary>
    public static bool NotSent(DateTime? typedAt, DateTime? activityAt, DateTime now) =>
        typedAt is { } at && now - at > NotSentAfter && !(activityAt > at.AddSeconds(1));
}
