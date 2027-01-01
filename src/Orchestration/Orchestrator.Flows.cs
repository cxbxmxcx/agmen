using System.Text.Json;
using System.Text.Json.Nodes;
using Agmen.Agents;
using Agmen.Flows;
using Agmen.Hosting;

namespace Agmen.Orchestration;

/// <summary>
/// The tools of session workflows: a step gets its task, hands back its result and asks its
/// helpers; the session that holds the workflow reads, changes and runs it.
/// </summary>
public sealed partial class Orchestrator
{
    private (HostedTab Host, FlowState Flow, FlowNode Node) StepOf(HostedTab from) =>
        _ws.NodeOf(from) ?? throw new ToolError("This session isn't a step of a workflow.");

    private string GetNodeTask(HostedTab from)
    {
        var (_, flow, node) = StepOf(from);
        return FlowBrief.For(flow, node, from.Cwd);
    }

    private string FinishNode(HostedTab from, JsonObject args)
    {
        var (host, _, node) = StepOf(from);
        // Some models pass an object as its JSON text.
        var output = args["output"] switch
        {
            null => null,
            JsonObject o => (JsonObject)o.DeepClone(),
            JsonValue v when v.TryGetValue<string>(out var s) && TryParse(s) is { } o => o,
            _ => throw new ToolError("output must be an object with the fields get_node_task lists."),
        };
        return _ws.FlowDo(host.Id, e => e.Finish(node.Id, Str(args, "outcome"), Str(args, "summary"), output, AgentProfiles.Id(from.Agent), from.Cwd));

        static JsonObject? TryParse(string s)
        {
            if (s.Trim().Length == 0) return new();
            try { return JsonNode.Parse(s) as JsonObject; }
            catch (JsonException) { return null; }
        }
    }

    private string AskNode(HostedTab from, JsonObject args)
    {
        var (host, _, node) = StepOf(from);
        return _ws.FlowDo(host.Id, e => e.Ask(node.Id, Str(args, "node"), Str(args, "request")));
    }

    private string UpdateGadget(HostedTab from, JsonObject args)
    {
        var (host, step) = _ws.NodeOf(from) is { } part ? (part.Host, part.Node.Id)
            : _ws.FlowOf(from.Id) is not null ? (from, FlowGadget.Session)
            : throw new ToolError("This session has no workflow, and isn't a step of one.");
        return _ws.FlowDo(host.Id, e => e.Report(step, Str(args, "gadget"), Number("add"), Number("value"), Number("goal"), Str(args, "note")));

        // Some models pass a number as text.
        double? Number(string name) => args[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<double>(out var d) => d,
            JsonValue v when v.TryGetValue<string>(out var s)
                && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            _ => throw new ToolError($"{name} must be a number."),
        };
    }

    private string GetWorkflow(HostedTab from)
    {
        var flow = _ws.NodeOf(from)?.Flow ?? _ws.FlowOf(from.Id)
                   ?? throw new ToolError("This session has no workflow. set_workflow makes one, when the user asks for it.");
        var answer = new JsonObject { ["workflow"] = JsonSerializer.SerializeToNode(flow.Definition, FlowDefinition.Json) };
        if (flow.Definition.Problems().Concat(flow.Definition.Warnings()).ToList() is { Count: > 0 } notes)
            answer["notes"] = new JsonArray(notes.Select(n => (JsonNode?)n).ToArray());
        if (flow.Run is { } run)
            answer["run"] = new JsonObject
            {
                ["state"] = run.State, ["task"] = run.Task,
                ["steps"] = new JsonArray(flow.Definition.Nodes.Select(n => (JsonNode?)StepState(run, n)).ToArray()),
                ["gadgets"] = new JsonArray(flow.Definition.Gadgets.Select(g => (JsonNode?)GadgetState(flow, g)).ToArray()),
                ["log"] = new JsonArray(run.Log.TakeLast(12).Select(l => (JsonNode?)$"{l.At.LocalDateTime:HH:mm} {l.Text}").ToArray()),
            };
        else answer["run"] = "not run yet";
        return answer.ToJsonString(FlowDefinition.Json);

        static JsonObject GadgetState(FlowState flow, FlowGadget g)
        {
            var steps = new JsonObject();
            foreach (var (step, value) in g.ByStep(flow.Definition, flow.Run)) steps[step] = value;
            var state = new JsonObject { ["id"] = g.Id, ["value"] = g.Value(flow.Definition, flow.Run), ["bySteps"] = steps };
            if (g.Most(flow.Run) is { } most) state[g.IsGoal ? "goal" : "limit"] = most;
            return state;
        }

        static JsonObject StepState(FlowRun run, FlowNode node)
        {
            var n = run.Nodes.GetValueOrDefault(node.Id) ?? new FlowNodeRun();
            var state = new JsonObject { ["id"] = node.Id, ["state"] = n.State, ["passes"] = n.Passes };
            if (n.Note is not null) state["note"] = n.Note;
            if (n.Last is { } last)
                state["lastResult"] = new JsonObject { ["outcome"] = last.Outcome, ["by"] = last.By, ["summary"] = last.Summary, ["output"] = last.Output.DeepClone() };
            return state;
        }
    }

    private string SetWorkflow(HostedTab from, JsonObject args)
    {
        var given = args["workflow"] switch
        {
            JsonObject o => o.ToJsonString(),
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => throw new ToolError("Pass the workflow: an object with its name, nodes and links."),
        };
        var definition = FlowDefinition.Parse(given);
        // A definition that doesn't mention gadgets keeps them, without the steps that are gone.
        bool kept = false;
        if (_ws.FlowOf(from.Id)?.Definition.Gadgets is { Count: > 0 } gadgets
            && (JsonNode.Parse(given) as JsonObject)?.Any(p => p.Key.Equals("gadgets", StringComparison.OrdinalIgnoreCase)) == false)
        {
            foreach (var g in gadgets)
            {
                var steps = g.Steps.Where(s => s == FlowGadget.Session || definition.Node(s) is { IsSession: true }).ToList();
                if (g.Steps.Count > 0 && steps.Count == 0) continue;
                g.Steps = steps;
                definition.Gadgets.Add(g);
                kept = true;
            }
        }
        if (_ws.FlowOf(from.Id) is { Run: { Open: true } run } old)
        {
            var gone = old.Definition.Nodes.Where(n => definition.Node(n.Id) is null && run.Nodes.GetValueOrDefault(n.Id) is { Active: true }).Select(n => n.Name).ToList();
            if (gone.Count > 0) throw new ToolError($"{string.Join(", ", gone)} has work under way. Stop the run first, or keep that step.");
        }
        _ws.SetFlow(from, definition);
        var notes = definition.Warnings().ToList();
        return $"'{definition.Name}' has {definition.Nodes.Count} steps and {definition.Links.Count} links, and shows in this session's Workflow tab."
               + (kept ? $" It keeps its gadgets: {string.Join(", ", definition.Gadgets.Select(g => g.Name))}." : "")
               + (notes.Count == 0 ? "" : " Worth a look: " + string.Join(" ", notes))
               + " Tell the user what you made. Start it with run_workflow when they ask.";
    }

    private string RunWorkflow(HostedTab from, JsonObject args)
    {
        switch (Str(args, "action")?.Trim().ToLowerInvariant() ?? "start")
        {
            case "start":
                var starts = _starts.TryGetValue(from.Id, out var list) ? list : _starts[from.Id] = new List<DateTime>();
                starts.RemoveAll(at => DateTime.UtcNow - at > TimeSpan.FromHours(1));
                if (starts.Count >= StartsPerHour) throw new ToolError($"You've started {StartsPerHour} runs or children in the last hour. Check with the user before starting more.");
                _ws.FlowStart(from, Str(args, "task") ?? "");
                starts.Add(DateTime.UtcNow);
                return "The run has started. End your turn: its result comes to you as a message. The user can follow it in this session's Workflow tab.";
            case "pause":
                _ws.FlowDo(from.Id, e => e.Pause());
                return "Paused. Steps that are working finish their pass, and nothing new starts.";
            case "continue":
                _ws.FlowDo(from.Id, e => e.Continue());
                return "The run goes on.";
            case "stop":
                _ws.FlowStop(from.Id);
                return "Stopped. The steps' sessions stay open.";
            case var other:
                throw new ToolError($"'{other}' isn't something a run can do. Use start, pause, continue or stop.");
        }
    }
}
