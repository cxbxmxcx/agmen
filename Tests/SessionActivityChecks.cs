using Agmen.Hosting;

namespace Agmen.Tests;

/// <summary>What a card and the status bar say about work still going on for a session.</summary>
internal static class SessionActivityChecks
{
    internal static void Run()
    {
        Check(SessionActivity.IsBackground(atRest: true, backgroundCommand: false, runningBelow: 2), "sessions working below");
        Check(SessionActivity.IsBackground(true, true, 0), "a background command");
        Check(!SessionActivity.IsBackground(true, false, 0), "nothing going on");
        Check(!SessionActivity.IsBackground(false, true, 3), "a session that is working itself");

        Same(SessionActivity.Below(2, 1, 1), "2 working, 1 starting, 1 needs you");
        Same(SessionActivity.Below(0, 0, 2), "2 need you");
        Same(SessionActivity.Below(0, 0, 0), "");
        Same(SessionActivity.Describe(true, false, 2, 0, 0), "your turn · below: 2 working");
        Same(SessionActivity.Describe(false, true, 0, 0, 0), "background command");
        Same(SessionActivity.Describe(true, true, 1, 0, 1), "your turn · below: 1 working, 1 needs you · background command");
        Same(SessionActivity.Describe(false, false, 0, 0, 0), "");

        // The "your turn" alert of a turn that ended while sessions under it still work.
        var (alert, held) = SessionActivity.YourTurn("finished", false, workGoesOn: true, busy: false, running: true, waiting: false);
        Check(alert is null && held, "the alert is held while work goes on");
        (alert, held) = SessionActivity.YourTurn(null, held, workGoesOn: true, busy: false, running: true, waiting: false);
        Check(alert is null && held, "the alert stays held while work goes on");
        (alert, held) = SessionActivity.YourTurn(null, held, workGoesOn: false, busy: false, running: true, waiting: false);
        Check(alert == "finished" && !held, "the alert comes once the work is done");
        (alert, held) = SessionActivity.YourTurn(null, true, workGoesOn: true, busy: true, running: true, waiting: false);
        Check(alert is null && !held, "a new turn drops a held alert");
        (alert, held) = SessionActivity.YourTurn(null, true, workGoesOn: false, busy: false, running: true, waiting: true);
        Check(alert is null && held, "a session that waits on the user keeps the alert held");
        (alert, held) = SessionActivity.YourTurn("finished", false, workGoesOn: false, busy: false, running: true, waiting: false);
        Check(alert == "finished" && !held, "with nothing going on, the alert comes at once");

        var typed = new DateTime(2026, 11, 24, 12, 0, 0);
        Check(SessionActivity.NotSent(typed, null, typed.AddSeconds(30)), "a message the session did nothing with");
        Check(!SessionActivity.NotSent(typed, null, typed.AddSeconds(10)), "a message typed just now");
        Check(!SessionActivity.NotSent(typed, typed.AddSeconds(5), typed.AddSeconds(30)), "a message the session acted on");
        Check(SessionActivity.NotSent(typed, typed.AddSeconds(-60), typed.AddSeconds(30)), "activity from before the message");
        Check(!SessionActivity.NotSent(null, null, typed), "no message typed");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Session activity was wrong for {what}.");
    }

    private static void Same(string actual, string expected)
    {
        if (actual != expected) throw new Exception($"Session activity said \"{actual}\", not \"{expected}\".");
    }
}
