using System.Globalization;
using System.Text.Json.Serialization;

namespace Agmen.Flows;

/// <summary>
/// A number a workflow keeps track of while it runs, such as tokens used or credits spent. Any
/// number of steps can feed it. Agmen counts some by itself; the rest come from the sessions,
/// which report with update_gadget as the gadget's instructions say.
/// </summary>
public sealed class FlowGadget
{
    public const string Updates = "updates", Tokens = "tokens", OutputTokens = "output-tokens", Passes = "passes";
    public const string Sum = "sum", Latest = "latest";
    public const string Pause = "pause", Warn = "warn", Goal = "goal";
    /// <summary>Stands for the session that holds the workflow, beside the ids of steps.</summary>
    public const string Session = "@session";

    internal static readonly string[] Sources = [Updates, Tokens, OutputTokens, Passes];
    internal static readonly string[] Shapes = ["number", "steps", "trend"];

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    /// <summary>updates: sessions report it. tokens, output-tokens, passes: Agmen counts.</summary>
    public string Source { get; set; } = Updates;
    /// <summary>The steps that feed it, by id; none means every step.</summary>
    public List<string> Steps { get; set; } = [];
    /// <summary>When and how the steps update it.</summary>
    public string Instructions { get; set; } = "";
    /// <summary>sum adds up what each step reported; latest is whatever was reported last.</summary>
    public string Combine { get; set; } = Sum;
    /// <summary>A step can't finish its pass before it has reported.</summary>
    public bool Required { get; set; }
    public double? Limit { get; set; }
    /// <summary>At the limit: pause the run, warn the user, or take it as a goal that is reached.</summary>
    public string AtLimit { get; set; } = Pause;
    /// <summary>number, steps (each step's share) or trend.</summary>
    public string Show { get; set; } = "number";

    [JsonIgnore] public bool Reported => Source == Updates;
    [JsonIgnore] public bool IsGoal => AtLimit == Goal;

    internal bool Takes(string step) => Steps.Count == 0 ? step != Session : Steps.Contains(step);

    // ------------------------------------------------------------ its value in a run

    /// <summary>What each step brought, in the order of the workflow.</summary>
    internal List<(string Step, double Value)> ByStep(FlowDefinition def, FlowRun? run)
    {
        if (run is null) return [];
        var reading = run.Gadgets.GetValueOrDefault(Id);
        var list = new List<(string, double)>();
        foreach (var step in def.Nodes.Select(n => n.Id).Append(Session))
        {
            double? value = Source switch
            {
                Updates => reading?.ByStep.TryGetValue(step, out var v) == true ? v : null,
                Passes => run.Nodes.GetValueOrDefault(step)?.Passes,
                _ => run.Usage.GetValueOrDefault(step) is { } u ? Source == OutputTokens ? u.Output : u.Input + u.Output : null,
            };
            if (value is { } has && (Reported || Takes(step) && has > 0)) list.Add((step, has));
        }
        return list;
    }

    /// <summary>Its value now; null before anything was reported or counted.</summary>
    internal double? Value(FlowDefinition def, FlowRun? run)
    {
        // A step that was removed keeps its part of what was reported.
        if (Reported)
            return run?.Gadgets.GetValueOrDefault(Id) is { ByStep.Count: > 0 } r ? Combine == Latest ? r.Last : r.ByStep.Values.Sum() : null;
        return ByStep(def, run) is { Count: > 0 } parts ? parts.Sum(p => p.Value) : null;
    }

    /// <summary>The limit, or the goal a step gave for this run.</summary>
    internal double? Most(FlowRun? run) => IsGoal ? run?.Gadgets.GetValueOrDefault(Id)?.Goal ?? Limit : Limit;

    internal bool IsLifted(FlowRun? run) => Limit is not null && run?.Gadgets.GetValueOrDefault(Id)?.Lifted == Limit;

    internal static string Format(double v)
    {
        var size = Math.Abs(v);
        return size >= 999_950 ? (v / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + "M"
            : size >= 10_000 ? (v / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "k"
            : v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>A value with its unit and limit, in words: "12 of 100 credits".</summary>
    internal string InWords(FlowDefinition def, FlowRun? run)
    {
        var unit = Unit.Length > 0 ? " " + Unit : Source is Tokens or OutputTokens ? " tokens" : Source == Passes ? " passes" : "";
        return Format(Value(def, run) ?? 0) + (Most(run) is { } most ? $" of {Format(most)}" : "") + unit;
    }
}

/// <summary>One change of a gadget, for its history and its trend.</summary>
public sealed record FlowPoint(DateTimeOffset At, double Value, string Step = "", string Note = "");

/// <summary>A gadget's state in one run.</summary>
public sealed class FlowReading
{
    internal const int MaxPoints = 200;

    public Dictionary<string, double> ByStep { get; set; } = new();
    public double Last { get; set; }
    public double? Goal { get; set; }
    public List<FlowPoint> Points { get; set; } = [];
    /// <summary>The pass in which each step last reported.</summary>
    public Dictionary<string, int> ReportedIn { get; set; } = new();
    /// <summary>The limit the user was already told about, so it is told once.</summary>
    public double? Told { get; set; }
    /// <summary>The limit the user let this run go past, so the steps aren't held to it any more.</summary>
    public double? Lifted { get; set; }
    /// <summary>It paused the run, which waits for the user.</summary>
    public bool Holds { get; set; }

    /// <summary>Keep a point. When there are many, every second old one goes, so the trend still covers the whole run.</summary>
    internal void Add(FlowPoint point)
    {
        Points.Add(point);
        if (Points.Count <= MaxPoints) return;
        var last = Points.Count - 1;
        Points = Points.Where((_, i) => i % 2 == 0 || i > last - 20).ToList();
    }
}

/// <summary>Tokens, as the agents' own records count them. Cached is input the model had read before, kept apart.</summary>
public sealed record FlowUsage(long Input, long Cached, long Output)
{
    internal static readonly FlowUsage None = new(0, 0, 0);

    internal FlowUsage Plus(FlowUsage o) => new(Input + o.Input, Cached + o.Cached, Output + o.Output);

    /// <summary>What was added since an earlier count. A count that went down adds nothing.</summary>
    internal FlowUsage Since(FlowUsage o) => new(Math.Max(0, Input - o.Input), Math.Max(0, Cached - o.Cached), Math.Max(0, Output - o.Output));

    internal FlowUsage Most(FlowUsage o) => new(Math.Max(Input, o.Input), Math.Max(Cached, o.Cached), Math.Max(Output, o.Output));
}
