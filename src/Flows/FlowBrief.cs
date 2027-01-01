using System.Text;
using System.Text.Json.Nodes;

namespace Agmen.Flows;

/// <summary>The words a step's session gets: what get_node_task answers, and the short messages typed in.</summary>
internal static class FlowBrief
{
    internal const string Tag = "[Agmen workflow]";

    /// <summary>Typed into the session when its pass starts. The work itself comes from get_node_task, so edits up to then count.</summary>
    internal static string Kick(FlowDefinition def, FlowNode node, FlowNodeRun n) =>
        $"{Tag} You are the step '{node.Name}' in the workflow '{def.Name}'"
        + (n.Request is { } r ? $", and '{def.Node(r.From)?.Name ?? r.From}' asks for your help" : n.Passes > 1 ? $", and this is pass {n.Passes}" : "")
        + ". Call get_node_task for your instructions, your inputs and the output to hand back. Do the work, then call finish_node.";

    internal static string Remind(FlowNode node) =>
        $"{Tag} You ended your turn, but '{node.Name}' hasn't handed back its result, so the workflow is waiting. "
        + "If the work is done, call finish_node. If something stops you, call finish_node with the outcome blocked and say what. "
        + "get_node_task shows your task again.";

    internal static string Answer(FlowDefinition def, FlowResult result) =>
        $"{Tag} Your helper '{def.Node(result.Node)?.Name ?? result.Node}' finished.\n\n{Render(def, result, heading: false)}\n\n"
        + "Go on with your own step, and call finish_node when it is done.";

    internal static string For(FlowState flow, FlowNode node, string folder)
    {
        var def = flow.Definition;
        var run = flow.Run;
        var n = run?.Nodes.GetValueOrDefault(node.Id);
        var text = new StringBuilder();
        text.AppendLine($"# Your step: {node.Name}");
        text.AppendLine($"A {node.Kind} step of the workflow '{def.Name}', in {folder}.");
        if (run is not { Open: true } || n is not { State: FlowNodeRun.Working or FlowNodeRun.Attention })
            text.AppendLine(run is { State: FlowRun.Paused } ? "The workflow is paused. Don't start anything; Agmen tells you when it goes on."
                : "You have no work under way now. Agmen tells you when you do.");
        else if (n.Passes > 1 && n.Request is null) text.AppendLine($"This is pass {n.Passes}.");

        if (run is not null) Section("The task of the whole workflow", run.Task);
        if (n?.Request is { } request)
            Section($"What '{def.Node(request.From)?.Name ?? request.From}' asks you to do", request.Text + "\n\nYour result goes back to that step, not along the workflow.");
        Section("Your instructions", node.Instructions);
        Section(node.Judges ? "What good looks like: judge the work against this" : "What good looks like: your result is measured against this", node.Good);

        if (n is { Request: null })
        {
            if (node.Inputs.Count > 0)
                Section("The inputs you expect", string.Join("\n", node.Inputs.Select(f => $"- {f.Name}: {FlowEngine.Describe(f)}"
                    + (n.Inputs.Any(r => r.Output.Any(p => p.Key.Equals(f.Name, StringComparison.OrdinalIgnoreCase))) ? ""
                        : n.Inputs.Count == 0 ? " (take it from the task)" : " (no step handed this over; look in their summaries)"))));
            if (n.Inputs.Count > 0)
                Section("What you were handed", string.Join("\n\n", n.Inputs.Select(r => Render(def, r, heading: true))));
            if (n.Last is { } before) Section("What you handed back last time", Render(def, before, heading: false));
        }

        var helpers = node.Helpers.Select(def.Node).OfType<FlowNode>().ToList();
        if (helpers.Count > 0)
            Section("Your helpers", "Hand a piece of work, such as a review, to one with ask_node, then end your turn. The result comes back to you as a message.\n"
                + string.Join("\n", helpers.Select(h => $"- {h.Id}: {h.Name}" + (FirstLine(h.Instructions) is { Length: > 0 } what ? $". {what}" : ""))));
        var gadgets = def.Gadgets.Where(g => g.Reported && g.Takes(node.Id)).ToList();
        if (gadgets.Count > 0)
            Section("Gadgets to keep current", "The user watches these numbers while you work. Report a change with update_gadget as soon as it happens, not only at the end. Report what really happened: never a guess given as a fact.\n"
                + string.Join("\n", gadgets.Select(g => $"- {g.Id}: {g.Name}, now {g.InWords(def, run)}."
                    + (g.Instructions.Trim().Length > 0 ? " " + g.Instructions.Trim().ReplaceLineEndings(" ") : "")
                    + (g.IsGoal || g.Limit is null ? "" : g.IsLifted(run) ? " The user let this run go past the limit, so it doesn't hold you back."
                        : " Don't go over the limit; if the work can't be done within it, finish as blocked and say what it needs.")
                    + (g.IsGoal ? " Set the goal with goal when you know it." : "")
                    + (g.Required ? " Report it in every pass, 0 when nothing changed." : ""))));
        if (FlowLimits.InWords(node.Tools) is { Length: > 0 } limits) Section("What you may not do in this step", limits);

        var back = new StringBuilder();
        back.AppendLine("Call finish_node once, when the work is done, with:");
        back.AppendLine(node.Kind == FlowNode.Gate
            ? "- outcome: pass when the work meets what good looks like, or fail to send it back. Judge strictly and from evidence: look at the work itself, not only at what was said about it."
            : "- outcome: done.");
        back.AppendLine(node.Kind == FlowNode.Gate
            ? "- summary: why. For a fail, list each thing to change so the next pass can act on it."
            : "- summary: what you did and what the next step needs to know.");
        if (node.Output.Trim().Length > 0) back.AppendLine($"The final output: {node.Output.Trim()}");
        if (node.Outputs.Count > 0)
        {
            back.AppendLine("- output: an object with exactly these fields, which Agmen checks:");
            foreach (var f in node.Outputs) back.AppendLine($"  - {f.Name}: {FlowEngine.Describe(f)}");
        }
        back.Append("If something you can't solve stops you, use the outcome blocked and say what you need. Put long work in files and hand back their paths.");
        Section("What to hand back", back.ToString());
        return text.ToString().TrimEnd().ReplaceLineEndings("\n");

        void Section(string title, string body)
        {
            if (body.Trim().Length > 0) text.AppendLine().AppendLine("## " + title).AppendLine(body.Trim());
        }
    }

    /// <summary>A result as text, for the next step, the user or the session that runs the workflow.</summary>
    internal static string Render(FlowDefinition def, FlowResult r, bool heading)
    {
        var text = new StringBuilder();
        var said = r.Outcome switch { "pass" => "passed the work", "fail" => "sent the work back", _ => "" };
        if (heading) text.AppendLine($"### From {(r.By == FlowEngine.You ? "the user, at " : "")}{def.Node(r.Node)?.Name ?? r.Node}" + (said.Length > 0 ? $", which {said}" : ""));
        else if (said.Length > 0) text.AppendLine($"Outcome: {r.Outcome}");
        if (r.Summary.Length > 0) text.AppendLine(r.Summary);
        foreach (var (name, value) in r.Output)
        {
            var shown = Show(value);
            text.AppendLine(shown.Contains('\n') ? $"{name}:\n{shown.TrimStart('\n')}" : $"{name}: {shown}");
        }
        return text.ToString().TrimEnd().ReplaceLineEndings("\n");
    }

    private static string Show(JsonNode? value) => value switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray { Count: 0 } => "none",
        JsonArray a => "\n" + string.Join("\n", a.Select(i => "- " + Show(i))),
        _ => value.ToJsonString(FlowDefinition.Json),
    };

    private static string FirstLine(string s)
    {
        var line = s.Trim().Split('\n')[0].Trim();
        return line.Length > 160 ? line[..157] + "..." : line;
    }
}
