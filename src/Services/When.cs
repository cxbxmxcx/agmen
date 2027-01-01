namespace Agmen.Services;

/// <summary>Times as Agmen's windows write them. The clock is the one Windows is set to: 2:37 PM, or 14:37.</summary>
public static class When
{
    /// <summary>The time alone for today, else with its day.</summary>
    public static string At(DateTime when) => when.Date == DateTime.Today ? $"{when:t}" : $"{when:MMM d}, {when:t}";

    /// <summary>The day, and the time to the second.</summary>
    public static string Exactly(DateTime when) => $"{when:MMM d}, {when:T}";

    /// <summary>How long ago it was.</summary>
    public static string Ago(DateTime when)
    {
        var age = DateTime.Now - when;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalDays < 2 ? $"{(int)age.TotalHours} h ago"
            : $"{(int)age.TotalDays} days ago";
    }

    /// <summary>How long ago it was within the hour, and after that when it was.</summary>
    public static string AgoOrAt(DateTime when)
    {
        var age = DateTime.Now - when;
        return age.TotalHours < 1 ? Ago(when)
            : when.Date == DateTime.Today ? $"today {when:t}"
            : when.Date == DateTime.Today.AddDays(-1) ? $"yesterday {when:t}"
            : age.TotalDays < 7 ? $"{when:ddd} {when:t}"
            : $"{when:MMM d}";
    }
}
