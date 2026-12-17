using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace Agmen.Flows;

public enum FlowEffectKind
{
    /// <summary>Give the step's session its work, starting the session when needed.</summary>
    Begin,
    /// <summary>The step's session ended its turn without handing anything back: remind it.</summary>
    Remind,
    /// <summary>A helper finished: pass its result to the step in Node.</summary>
    Answer,
    /// <summary>The step, or a loop at its limit, waits for the user.</summary>
    AskUser,
    /// <summary>A gadget reached its limit; Node holds the gadget's id.</summary>
    Limit,
    /// <summary>The run is over.</summary>
    Ended,
}

/// <summary>Something the workspace has to do because the run moved on.</summary>
public sealed record FlowEffect(FlowEffectKind Kind, string Node = "", FlowResult? Result = null);

/// <summary>
/// The rules of a run: which step starts when, where results go, when a loop has had its
/// passes. It changes the run's state and lists what the workspace should do in
/// <see cref="Effects"/>; it starts no sessions itself. The definition can change during the
/// run: everything is looked up when it's needed, and <see cref="Reconcile"/> settles the rest.
/// </summary>
internal sealed class FlowEngine(FlowState flow, Func<DateTimeOffset>? clock = null)
{
    internal const string You = "you";
    internal const int MaxAsks = 6, MaxSummary = 8000, MaxOutput = 60_000;
    private const int MaxWaitingRequests = 5, MaxLog = 300;

    internal List<FlowEffect> Effects { get; } = [];

    private FlowDefinition Def => flow.Definition;
    private FlowRun Run => flow.Run ?? throw new FlowError("This workflow isn't running.");
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.Now;

    // ------------------------------------------------------------ the run

    internal void Start(string task)
    {
        if (flow.Run is { Open: true }) throw new FlowError("This workflow is already running. Stop that run first.");
        if (string.IsNullOrWhiteSpace(task)) throw new FlowError("Say what the run should do.");
        if (Def.Nodes.Count == 0) throw new FlowError("This workflow has no steps yet.");
        Def.Check();
        flow.Run = new FlowRun { Task = task.Trim(), StartedAt = Now };
        Note("Run started");
        foreach (var n in Def.Starts()) Activate(n);
    }

    internal void Pause()
    {
        if (Run.State != FlowRun.Running) return;
        Run.State = FlowRun.Paused;
        Note("Paused: steps under way finish, and nothing new starts");
    }

    internal void Continue()
    {
        if (Run.State != FlowRun.Paused) return;
        Run.State = FlowRun.Running;
        foreach (var g in Def.Gadgets)
            if (Run.Gadgets.GetValueOrDefault(g.Id) is { Holds: true } r && g.Value(Def, Run) >= g.Limit)
            {
                r.Lifted = g.Limit;
                Note($"You let the run go past the limit of {g.Name}");
            }
        foreach (var g in Run.Gadgets.Values) g.Holds = false;
        Note("Continued");
        foreach (var (id, n) in Run.Nodes.ToList())
            if (n.State == FlowNodeRun.Held) Begin(id, n);
        Settle();
    }

    internal void Stop(string why = "Stopped by you") => End(FlowRun.Stopped, why);

    /// <summary>
    /// The workspace opened again. The sessions were stopped, so the run waits, and steps that
    /// were under way get their work again when the user continues it.
    /// </summary>
    internal void AfterRestart()
    {
        if (flow.Run is not { Open: true } run) return;
        run.State = FlowRun.Paused;
        foreach (var n in run.Nodes.Values)
            if (n.State == FlowNodeRun.Working) (n.State, n.Reminded) = (FlowNodeRun.Held, false);
        Note("Paused because Agmen closed");
    }

    private void End(string state, string why)
    {
        if (!Run.Open) return;
        Run.State = state;
        Run.EndedAt = Now;
        Run.AtLimit.Clear();
        foreach (var g in Run.Gadgets.Values) g.Holds = false;
        foreach (var n in Run.Nodes.Values)
        {
            if (n.Active) n.State = n.Results.Count > 0 ? FlowNodeRun.Done : FlowNodeRun.Idle;
            n.Note = null;
            n.Request = null;
            n.Requests.Clear();
            n.Arrived.Clear();
        }
        Note(why);
        Effects.Add(new(FlowEffectKind.Ended));
    }

    // ------------------------------------------------------------ steps

    private void Activate(FlowNode node, FlowRequest? request = null)
    {
        var n = Run.Node(node.Id);
        // The results it works from: what just arrived, and for the other steps before it their
        // latest. A loop's result counts only when it's what sent the work here.
        n.Inputs = request is not null ? [] : WithJudged(node.Id, Def.Links.Where(l => l.To == node.Id)
            .Select(l => n.Arrived.TryGetValue(l.Id, out var arrived) ? arrived
                : !Def.IsLoop(l) && Run.Node(l.From).Last is { } last && Follows(l, last.Outcome) ? last : null)
            .OfType<FlowResult>());
        if (request is null) n.Arrived.Clear();
        n.Request = request;
        n.Passes++;
        n.Asked = 0;
        Begin(node.Id, n);
    }

    /// <summary>
    /// The results with, after a gate's or the user's verdict, the work it was about: the next
    /// step needs the work, not only that it passed. A step doesn't get its own work back.
    /// </summary>
    private List<FlowResult> WithJudged(string id, IEnumerable<FlowResult> results)
    {
        var all = results.ToList();
        foreach (var verdict in all.Where(r => Def.Node(r.Node) is { Judges: true }).ToList())
            all.AddRange(Run.Node(verdict.Node).Inputs.Where(r => r.Node != id && all.All(o => o.Node != r.Node)));
        return all;
    }

    private void Begin(string id, FlowNodeRun n)
    {
        n.Reminded = false;
        n.Note = null;
        n.Since = Now;
        if (Def.Node(id) is not { } node) return;
        if (!node.IsSession)
        {
            n.State = FlowNodeRun.Asking;
            Note($"{node.Name} waits for your decision");
            Effects.Add(new(FlowEffectKind.AskUser, id));
        }
        else if (Run.State == FlowRun.Paused) n.State = FlowNodeRun.Held;
        else
        {
            n.State = FlowNodeRun.Working;
            Note($"{node.Name} started pass {n.Passes}" + (n.Request is { } r ? $", for {NameOf(r.From)}" : ""));
            Effects.Add(new(FlowEffectKind.Begin, id));
        }
    }

    /// <summary>A step hands back its result, from its session or from the user. Returns what happens next, in words.</summary>
    internal string Finish(string id, string? outcome, string? summary, JsonObject? output, string by, string? folder = null)
    {
        var node = Def.Node(id) ?? throw new FlowError("This step is no longer in the workflow.");
        if (flow.Run is not { Open: true } run) throw new FlowError("The workflow isn't running, so there is nothing to hand back.");
        var n = run.Node(id);
        if (!n.Active || n.State == FlowNodeRun.Held) throw new FlowError($"{node.Name} has no work under way, so there is nothing to hand back.");

        outcome = string.IsNullOrWhiteSpace(outcome) ? node.Judges ? null : "done" : outcome.Trim().ToLowerInvariant();
        string[] allowed = node.Judges ? ["pass", "fail", "blocked"] : ["done", "blocked"];
        if (outcome is null || !allowed.Contains(outcome))
            throw new FlowError($"{node.Name} is a {node.Kind} step: its outcome is {string.Join(", ", allowed[..^1])} or {allowed[^1]}.");
        summary = summary?.Trim() ?? "";
        if (summary.Length > MaxSummary) throw new FlowError($"The summary has {summary.Length} characters; the most is {MaxSummary}. Put long work in a file and name it.");
        if (by != You && summary.Length == 0) throw new FlowError("Give a summary: what you did, or why you judge it this way.");

        if (outcome == "blocked")
        {
            NeedAttention(id, summary);
            return "The workflow waits at your step, and the user is told what blocks you. When they have sorted it out, finish the step and call finish_node again.";
        }
        if (by != You && Def.Gadgets.Where(g => g is { Reported: true, Required: true } && g.Takes(id)
                && run.Gadgets.GetValueOrDefault(g.Id)?.ReportedIn.GetValueOrDefault(id) != n.Passes).ToList() is { Count: > 0 } silent)
            throw new FlowError($"Report {string.Join(" and ", silent.Select(g => $"{g.Name} (gadget {g.Id})"))} with update_gadget before you finish. If nothing changed in this pass, add 0.");
        output = by == You ? output ?? new() : CheckOutput(node, output ?? new(), folder);
        var result = new FlowResult { Node = id, Pass = n.Passes, Outcome = outcome, Summary = summary, Output = output, By = by, At = Now };
        n.Results.Add(result);
        n.State = FlowNodeRun.Done;
        n.Note = null;
        run.AtLimit.RemoveAll(l => l.StartsWith(id + ">", StringComparison.Ordinal));
        Note($"{node.Name} " + (outcome switch { "pass" => "passed the work", "fail" => "sent the work back", _ => "finished" })
             + (n.Passes > 1 ? $" on pass {n.Passes}" : ""));

        string next;
        if (n.Request is { } request)
        {
            n.Request = null;
            Effects.Add(new(FlowEffectKind.Answer, request.From, result));
            next = $"Your result goes to {NameOf(request.From)}, which asked for it.";
        }
        else next = Follow(node, result);
        Settle();
        return run.Open ? next + " You're done with this pass: end your turn." : "That was the last step, and the run is over. End your turn.";
    }

    // ------------------------------------------------------------ gadgets

    /// <summary>A step, or the session that holds the workflow, reports a gadget's number. Returns where it stands, in words.</summary>
    internal string Report(string step, string? id, double? add, double? value, double? goal, string? note)
    {
        if (flow.Run is not { } run) throw new FlowError("The workflow hasn't run yet, so its gadgets have nothing to count.");
        var mine = Def.Gadgets.Where(g => g.Reported && (step == FlowGadget.Session || g.Takes(step))).ToList();
        if (mine.Count == 0) throw new FlowError("There is no gadget here for you to update.");
        id = id?.Trim();
        var gadget = mine.FirstOrDefault(g => g.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || g.Name.Equals(id, StringComparison.OrdinalIgnoreCase))
                     ?? throw new FlowError($"The gadgets you can update are {string.Join(", ", mine.Select(g => g.Id))}.");
        if (add is null == value is null && !(goal is not null && add is null)) throw new FlowError("Give either add, to add to the number, or value, to set it.");
        if (new[] { add, value, goal }.Any(v => v is { } x && !double.IsFinite(x))) throw new FlowError("That isn't a number.");
        if (goal is not null && !gadget.IsGoal) throw new FlowError($"{gadget.Name} has a limit, not a goal. Only the user changes it.");
        if (goal is <= 0) throw new FlowError("A goal is more than 0.");

        var r = run.Gadget(gadget.Id);
        if (goal is not null) r.Goal = goal;
        bool latest = gadget.Combine == FlowGadget.Latest;
        if (add is not null || value is not null)
        {
            r.Last = value ?? (latest ? r.Last : r.ByStep.GetValueOrDefault(step)) + add!.Value;
            r.ByStep[step] = r.Last;
            note = (note ?? "").Trim().ReplaceLineEndings(" ");
            r.Add(new(Now, gadget.Value(Def, run) ?? 0, step, note.Length > 200 ? note[..199] + "…" : note));
        }
        if (run.Nodes.GetValueOrDefault(step) is { } n) r.ReportedIn[step] = n.Passes;
        CheckLimits();
        var stands = $"{gadget.Name} is at {gadget.InWords(Def, run)}.";
        if (gadget.IsGoal || gadget.Limit is not { } most || !((gadget.Value(Def, run) ?? 0) >= most)) return stands;
        if (gadget.IsLifted(run)) return stands + " The user let this run go past the limit, so go on with your work.";
        return stands + (gadget.AtLimit == FlowGadget.Pause
            ? " That is the limit. Don't add to it any more: finish with what you have, or finish as blocked and say what is still needed."
            : " That is the limit, and the user has been told.");
    }

    /// <summary>A session that was there before the run: count only what it uses from here on.</summary>
    internal void MeterFrom(string session, FlowUsage? now) => Run.Meters[session] = now;

    /// <summary>Count what a session used since the last look for a step. True when that was anything.</summary>
    internal bool Meter(string step, string session, FlowUsage now)
    {
        if (Run.Meters.TryGetValue(session, out var seen) && seen is null)
        {
            Run.Meters[session] = now;
            return false;
        }
        seen ??= FlowUsage.None;
        var more = now.Since(seen);
        if (more == FlowUsage.None) return false;
        Run.Meters[session] = now.Most(seen);
        Run.Usage[step] = (Run.Usage.GetValueOrDefault(step) ?? FlowUsage.None).Plus(more);
        return true;
    }

    /// <summary>After counting: keep the trend of the gadgets Agmen counts, and see to their limits.</summary>
    internal void Metered()
    {
        foreach (var g in Def.Gadgets.Where(g => !g.Reported))
        {
            if (g.Value(Def, Run) is not { } value) continue;
            var r = Run.Gadget(g.Id);
            if (r.Points.LastOrDefault() is { } last && (last.Value == value || Now - last.At < TimeSpan.FromSeconds(20))) continue;
            r.Add(new(Now, value));
        }
        CheckLimits();
    }

    private void CheckLimits()
    {
        if (!Run.Open) return;
        foreach (var g in Def.Gadgets)
        {
            if (g.IsGoal || g.Limit is not { } most || !(g.Value(Def, Run) >= most)) continue;
            var r = Run.Gadget(g.Id);
            if (r.Told == most) continue;
            r.Told = most;
            bool pause = g.AtLimit == FlowGadget.Pause;
            Note($"{g.Name} reached its limit: {g.InWords(Def, Run)}" + (pause ? ", so the run is paused" : ""));
            if (pause)
            {
                r.Holds = true;
                Run.State = FlowRun.Paused;
            }
            Effects.Add(new(FlowEffectKind.Limit, g.Id));
        }
    }

    internal static bool Follows(FlowLink link, string outcome) =>
        link.When == FlowLink.Always || link.When == (outcome == "fail" ? FlowLink.Fail : FlowLink.Pass);

    private string Follow(FlowNode node, FlowResult result)
    {
        var to = new List<string>();
        foreach (var link in Def.Links.Where(l => l.From == node.Id && Follows(l, result.Outcome)).ToList())
        {
            if (!Run.Open) break;
            if (Take(link, result)) to.Add(NameOf(link.To));
        }
        return to.Count == 0 ? "Nothing follows from your step right now." : $"Your result goes to {string.Join(" and ", to)}.";
    }

    private bool Take(FlowLink link, FlowResult result)
    {
        if (link.MaxPasses is not { } max || Run.Taken.GetValueOrDefault(link.Id) < max)
        {
            Deliver(link, result);
            return true;
        }
        var loop = $"{NameOf(link.From)} → {NameOf(link.To)}";
        switch (link.AtLimit)
        {
            case "stop":
                End(FlowRun.Stopped, $"Stopped: {loop} reached its limit of {max}");
                break;
            case "continue":
                Note($"{loop} reached its limit of {max}, so the run goes on");
                GoOn(link, result);
                break;
            default:
                if (!Run.AtLimit.Contains(link.Id)) Run.AtLimit.Add(link.Id);
                Note($"{loop} reached its limit of {max} and waits for you");
                Effects.Add(new(FlowEffectKind.AskUser, link.From));
                break;
        }
        return false;
    }

    private void Deliver(FlowLink link, FlowResult result)
    {
        Run.Taken[link.Id] = Run.Taken.GetValueOrDefault(link.Id) + 1;
        Run.Node(link.To).Arrived[link.Id] = result;
    }

    /// <summary>Past a loop that has had its passes: the links a pass would have taken, when the loop was a fail.</summary>
    private void GoOn(FlowLink link, FlowResult result)
    {
        if (link.When != FlowLink.Fail) return;
        foreach (var l in Def.Links.Where(l => l.From == link.From && l.When == FlowLink.Pass).ToList())
            if (Run.Open) Take(l, result);
    }

    /// <summary>The user's answer for a loop at its limit: again, continue or stop.</summary>
    internal void AnswerLimit(string linkId, string choice)
    {
        if (choice is not ("again" or "continue" or "stop")) throw new FlowError("Choose again, continue or stop.");
        if (!Run.AtLimit.Remove(linkId)) throw new FlowError("That loop isn't waiting for you any more.");
        if (choice == "stop")
        {
            Stop();
            return;
        }
        if (Def.Links.FirstOrDefault(l => l.Id == linkId) is { } link && Run.Node(link.From).Last is { } result)
        {
            Note(choice == "again" ? "You allowed one more pass" : "You let the run go on");
            if (choice == "again") Deliver(link, result);
            else GoOn(link, result);
        }
        Settle();
    }

    /// <summary>Start every step that has what it waits for, and end the run when nothing is left to do.</summary>
    private void Settle()
    {
        if (flow.Run is not { Open: true } run) return;
        foreach (var node in Def.Ordered())
        {
            var n = run.Node(node.Id);
            if (n.Active) continue;
            if (n.Requests.Count > 0)
            {
                var request = n.Requests[0];
                n.Requests.RemoveAt(0);
                Activate(node, request);
            }
            else if (n.Arrived.Count > 0 && Ready(node, n)) Activate(node);
        }
        if (!run.Busy) End(FlowRun.Done, "Run finished");
    }

    private bool Ready(FlowNode node, FlowNodeRun n)
    {
        if (node.StartOnAny || Def.Links.Any(l => n.Arrived.ContainsKey(l.Id) && Def.IsLoop(l))) return true;
        var missing = Def.Forward(node.Id).Where(l => !n.Arrived.ContainsKey(l.Id)).Select(l => l.From).Distinct().ToList();
        if (missing.Count == 0) return true;
        // A branch the run didn't take never arrives. Wait only for steps that work under way can still reach.
        var active = Run.Nodes.Where(p => p.Value.Active && p.Value.Request is null).Select(p => p.Key)
            .Concat(Def.Links.Where(l => Run.AtLimit.Contains(l.Id)).Select(l => l.From)).ToList();
        return !active.Any(a => missing.Any(m => Def.Reaches(a, m)));
    }

    // ------------------------------------------------------------ helpers

    /// <summary>One step asks another for a piece of work, such as a review. The result comes back to it.</summary>
    internal string Ask(string from, string? to, string? text)
    {
        var node = Def.Node(from) ?? throw new FlowError("This step is no longer in the workflow.");
        if (flow.Run is not { Open: true } || Run.Node(from) is not { State: FlowNodeRun.Working or FlowNodeRun.Attention } n)
            throw new FlowError("Your step has no work under way.");
        var helpers = node.Helpers.Select(Def.Node).OfType<FlowNode>().ToList();
        if (helpers.Count == 0) throw new FlowError("Your step has no helpers. The user sets them in the Workflow tab.");
        to = to?.Trim();
        var helper = helpers.FirstOrDefault(h => h.Id.Equals(to, StringComparison.OrdinalIgnoreCase) || h.Name.Equals(to, StringComparison.OrdinalIgnoreCase))
                     ?? throw new FlowError($"Your helpers are {string.Join(", ", helpers.Select(h => h.Id))}.");
        if (string.IsNullOrWhiteSpace(text)) throw new FlowError("Say what you want done, with the context it needs.");
        if (text.Length > MaxOutput) throw new FlowError($"The request has {text.Length} characters; the most is {MaxOutput}. Put it in a file and name it.");
        if (n.Asked >= MaxAsks) throw new FlowError($"You have asked helpers {MaxAsks} times in this pass, which is the most. Finish with what you have.");
        for (var r = n.Request; r is not null; r = Run.Node(r.From).Request)
            if (r.From == helper.Id) throw new FlowError($"{helper.Name} is waiting for you, so it can't help you.");
        var h = Run.Node(helper.Id);
        if (h.Requests.Count >= MaxWaitingRequests) throw new FlowError($"{helper.Name} already has {MaxWaitingRequests} requests waiting.");
        var request = new FlowRequest(from, text.Trim());
        n.Asked++;
        if (h.Active)
        {
            h.Requests.Add(request);
            return $"{helper.Name} is busy and takes your request next. End your turn; its result comes to you as a message.";
        }
        Activate(helper, request);
        return $"{helper.Name} has your request. End your turn; its result comes to you as a message. Then go on with your step.";
    }

    internal bool WaitsForHelper(string id) => flow.Run is { } run
        && run.Nodes.Values.Any(n => n.Active && n.Request?.From == id || n.Requests.Any(r => r.From == id));

    // ------------------------------------------------------------ when a step stalls

    /// <summary>The step's session ended a turn that the workflow started, and handed nothing back.</summary>
    internal void TurnEnded(string id)
    {
        if (flow.Run is not { Open: true } run || run.Node(id) is not { State: FlowNodeRun.Working } n || WaitsForHelper(id)) return;
        if (n.Reminded)
        {
            NeedAttention(id, "Its session ended its turn twice without handing back a result.");
            return;
        }
        n.Reminded = true;
        Effects.Add(new(FlowEffectKind.Remind, id));
    }

    internal void NeedAttention(string id, string why)
    {
        if (flow.Run is not { Open: true } run || run.Node(id) is not { Active: true } n) return;
        n.State = FlowNodeRun.Attention;
        n.Note = why;
        Note($"{NameOf(id)} needs you: {why}");
        Effects.Add(new(FlowEffectKind.AskUser, id));
    }

    /// <summary>Do a step's pass again, or give it another with the latest results, and carry on from there.</summary>
    internal void RunFrom(string id)
    {
        var node = Def.Node(id) ?? throw new FlowError("This step is no longer in the workflow.");
        if (!Run.Open)
        {
            Def.Check();
            (Run.State, Run.EndedAt) = (FlowRun.Running, null);
        }
        Run.AtLimit.RemoveAll(l => l.StartsWith(id + ">", StringComparison.Ordinal));
        var n = Run.Node(id);
        if (n.Active) Begin(id, n);
        else Activate(node);
    }

    /// <summary>The definition changed: drop what belongs to steps and links that are gone, and go on from there.</summary>
    internal void Reconcile()
    {
        if (flow.Run is not { } run) return;
        foreach (var gone in run.Nodes.Keys.Where(id => Def.Node(id) is null).ToList()) run.Nodes.Remove(gone);
        var links = Def.Links.Select(l => l.Id).ToHashSet();
        run.AtLimit.RemoveAll(l => !links.Contains(l));
        foreach (var (id, n) in run.Nodes.ToList())
        {
            foreach (var gone in n.Arrived.Keys.Where(l => !links.Contains(l)).ToList()) n.Arrived.Remove(gone);
            n.Requests.RemoveAll(r => Def.Node(r.From) is null);
            // It became a decision of the user's while a session had it, or the other way round.
            if (run.Open && n.Active && Def.Node(id)!.IsSession == (n.State == FlowNodeRun.Asking)) Begin(id, n);
        }
        Settle();
    }

    // ------------------------------------------------------------ the output's format

    /// <summary>The output as the step defines it, or an error that says what to change.</summary>
    internal static JsonObject CheckOutput(FlowNode node, JsonObject output, string? folder)
    {
        var problems = new List<string>();
        var result = new JsonObject();
        foreach (var f in node.Outputs)
        {
            var key = output.Select(p => p.Key).FirstOrDefault(k => k.Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            var value = key is null ? null : output[key];
            if (value is null || value is JsonValue v && v.TryGetValue<string>(out var blank) && string.IsNullOrWhiteSpace(blank))
            {
                if (f.Required) problems.Add($"'{f.Name}' is missing ({Describe(f)})");
                continue;
            }
            if (Convert(f, value, folder, out var wrong) is { } good) result[f.Name] = good;
            else problems.Add($"'{f.Name}' {wrong}");
        }
        var unknown = output.Select(p => p.Key).Where(k => node.Outputs.All(f => !f.Name.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0 && node.Outputs.Count > 0)
            problems.Add($"{string.Join(", ", unknown.Select(u => $"'{u}'"))} {(unknown.Count == 1 ? "isn't" : "aren't")} in this step's output");
        else foreach (var key in unknown) result[key] = output[key]?.DeepClone();
        if (problems.Count > 0)
            throw new FlowError("The output doesn't have the form this step hands back: " + string.Join("; ", problems) + ". Correct it and call finish_node again.");
        int length = result.ToJsonString().Length;
        if (length > MaxOutput) throw new FlowError($"The output has {length} characters; the most is {MaxOutput}. Put long work in a file and hand back its path.");
        return result;
    }

    private static JsonNode? Convert(FlowField f, JsonNode value, string? folder, out string wrong)
    {
        wrong = f.Type switch
        {
            "number" => "must be a number",
            "yesno" => "must be true or false",
            "list" => "must be a list",
            "file" => "must be the path of a file or folder that exists",
            _ => "must be text",
        };
        var text = value is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;
        switch (f.Type)
        {
            case "number":
                if (value.GetValueKind() == System.Text.Json.JsonValueKind.Number) return value.DeepClone();
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? JsonValue.Create(d) : null;
            case "yesno":
                if (value is JsonValue b && b.TryGetValue<bool>(out var flag)) return JsonValue.Create(flag);
                return text?.ToLowerInvariant() switch { "yes" or "true" => JsonValue.Create(true), "no" or "false" => JsonValue.Create(false), _ => null };
            case "list":
                return value is JsonArray ? value.DeepClone() : null;
            case "file":
                if (text is null) return null;
                try
                {
                    var path = Path.GetFullPath(text, folder ?? Environment.CurrentDirectory);
                    return Path.Exists(path) ? JsonValue.Create(path) : null;
                }
                catch (ArgumentException) { return null; }
            default:
                return text is not null ? JsonValue.Create(text) : JsonValue.Create(value.ToJsonString(FlowDefinition.Json));
        }
    }

    internal static string Describe(FlowField f)
    {
        var type = f.Type switch { "number" => "a number", "yesno" => "true or false", "list" => "a list", "file" => "a file path", _ => "text" };
        return type + (f.Required ? "" : ", optional") + (f.Description.Trim().Length > 0 ? ": " + f.Description.Trim() : "");
    }

    // ------------------------------------------------------------ for showing

    /// <summary>The results the run ended on: those no later step worked from.</summary>
    internal static List<FlowResult> Final(FlowState flow)
    {
        if (flow.Run is not { } run) return [];
        var def = flow.Definition;
        var last = def.Nodes.Where(n => !def.IsHelperOnly(n)).Select(n => run.Nodes.GetValueOrDefault(n.Id)?.Last).OfType<FlowResult>().ToList();
        var ends = last.Where(r => !def.Links.Any(l => l.From == r.Node && Follows(l, r.Outcome)
            && run.Nodes.GetValueOrDefault(l.To)?.Last is { } after && after.At >= r.At)).ToList();
        return ends.Count > 0 ? ends : last.OrderByDescending(r => r.At).Take(1).ToList();
    }

    private string NameOf(string id) => Def.Node(id)?.Name ?? id;

    private void Note(string text)
    {
        Run.Log.Add(new(Now, text));
        if (Run.Log.Count > MaxLog) Run.Log.RemoveRange(0, Run.Log.Count - MaxLog);
    }
}
