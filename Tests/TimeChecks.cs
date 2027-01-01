using System.Globalization;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Times in Agmen's windows follow the clock Windows is set to, and read as an age while they are recent.</summary>
internal static class TimeChecks
{
    internal static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            DateTime now = DateTime.Now, today = now.Date.AddHours(14).AddMinutes(5), past = new(now.Year - 1, 3, 9, 14, 5, 7);
            foreach (var (culture, clock, exact) in new[] { ("en-US", "2:05 PM", "2:05:07 PM"), ("en-GB", "14:05", "14:05:07") })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Same(clock, When.At(today), "a time today");
                Same($"Mar 9, {clock}", When.At(past), "a time last year");
                Same($"Mar 9, {exact}", When.Exactly(past), "a time to the second");
                Same($"yesterday {clock}", When.AgoOrAt(today.AddDays(-1)), "a time yesterday");
                Same("Mar 9", When.AgoOrAt(past), "a day last year");
            }
            Same("just now", When.Ago(now), "this moment");
            Same("59 min ago", When.Ago(now.AddMinutes(-59.9)), "almost an hour");
            Same("47 h ago", When.Ago(now.AddHours(-47.9)), "almost two days");
            Same("2 days ago", When.Ago(now.AddHours(-49)), "two days");
            Same("5 min ago", When.AgoOrAt(now.AddMinutes(-5)), "five minutes");
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    private static void Same(string expected, string actual, string what)
    {
        // .NET writes a narrow no-break space before PM in some cultures.
        actual = actual.Replace('\u202f', ' ');
        if (actual != expected) throw new Exception($"{what} reads \"{actual}\", not \"{expected}\".");
    }
}
