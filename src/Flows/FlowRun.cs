using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Agmen.Flows;

/// <summary>What a step handed back at the end of one pass.</summary>
public sealed class FlowResult
{
    public string Node { get; set; } = "";
    public int Pass { get; set; }
    /// <summary>done, pass, fail or blocked.</summary>
    public string Outcome { get; set; } = "done";
    public string Summary { get; set; } = "";
    public JsonObject Output { get; set; } = new();
    /// <summary>The agent that did it, by id; "you" when the user decided.</summary>
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>A piece of work one step asked another to do with ask_node.</summary>
public sealed record FlowRequest(string From, string Text);

/// <summary>Where a step stands in the run.</summary>
public sealed class FlowNodeRun
{
    public const string Idle = "idle", Held = "held", Working = "working", Asking = "asking", Attention = "attention", Done = "done";

    /// <summary>
    /// idle: not reached yet. held: ready, but the run is paused. working: its session has the
    /// work. asking: it waits for the user's decision. attention: it stopped without a result.
    /// done: it handed one back.
    /// </summary>
    public string State { get; set; } = Idle;
    public int Passes { get; set; }
    /// <summary>The results this pass works from.</summary>
    public List<FlowResult> Inputs { get; set; } = [];
    /// <summary>Results that arrived for the next pass, by the link they came along.</summary>
    public Dictionary<string, FlowResult> Arrived { get; set; } = new();
    public List<FlowResult> Results { get; set; } = [];
    /// <summary>Set while it works for another step rather than in its own place.</summary>
    public FlowRequest? Request { get; set; }
    public List<FlowRequest> Requests { get; set; } = [];
    /// <summary>How many pieces of work it has sent to helpers in this pass.</summary>
    public int Asked { get; set; }
    public bool Reminded { get; set; }
    /// <summary>Why it needs attention.</summary>
    public string? Note { get; set; }
    public DateTimeOffset? Since { get; set; }

    [JsonIgnore] public FlowResult? Last => Results.LastOrDefault();
    /// <summary>Its pass is under way, so results that arrive wait for the next one.</summary>
    [JsonIgnore] public bool Active => State is Held or Working or Asking or Attention;
}

public sealed record FlowEvent(DateTimeOffset At, string Text);

/// <summary>One run of a workflow.</summary>
public sealed class FlowRun
{
    public const string Running = "running", Paused = "paused", Done = "done", Stopped = "stopped";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Task { get; set; } = "";
    public string State { get; set; } = Running;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public Dictionary<string, FlowNodeRun> Nodes { get; set; } = new();
    /// <summary>How many times each link was taken, by its id.</summary>
    public Dictionary<string, int> Taken { get; set; } = new();
    /// <summary>Loops at their limit that wait for the user, by link id.</summary>
    public List<string> AtLimit { get; set; } = [];
    public List<FlowEvent> Log { get; set; } = [];
    /// <summary>What the gadgets stand at, by gadget id.</summary>
    public Dictionary<string, FlowReading> Gadgets { get; set; } = new();
    /// <summary>The tokens each step used in this run, by step id.</summary>
    public Dictionary<string, FlowUsage> Usage { get; set; } = new();
    /// <summary>
    /// Each session's own count when it was last looked at, by session id. None marks a session
    /// from before this run whose count wasn't known yet: its first count is where it starts.
    /// </summary>
    public Dictionary<string, FlowUsage?> Meters { get; set; } = new();

    [JsonIgnore] public bool Open => State is Running or Paused;

    public FlowNodeRun Node(string id) => Nodes.TryGetValue(id, out var n) ? n : Nodes[id] = new();

    public FlowReading Gadget(string id) => Gadgets.TryGetValue(id, out var r) ? r : Gadgets[id] = new();

    /// <summary>It has work under way or a question for the user.</summary>
    internal bool Busy => Nodes.Values.Any(n => n.Active) || AtLimit.Count > 0;
}

/// <summary>A session's workflow and its latest run, as saved with the workspace.</summary>
public sealed class FlowState
{
    public FlowDefinition Definition { get; set; } = new();
    public FlowRun? Run { get; set; }
}
