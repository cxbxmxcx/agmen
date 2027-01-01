using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agmen.Agents;
using Agmen.Flows;
using Agmen.Hosting;
using Agmen.Mcp;

namespace Agmen.Tests;

/// <summary>
/// Session workflows: definitions are checked and round-trip, results flow along the links,
/// loops end at their limit, steps wait for the right results, output has its form, helpers
/// answer the step that asked, and a run survives pauses, restarts and edits.
/// </summary>
internal static class FlowChecks
{
    internal static void Run()
    {
        Definitions();
        Templates();
        GateLoop();
        PassedOn();
        Joins();
        Limits();
        OutputForm();
        Helpers();
        StallsAndAttention();
        PauseRestartStop();
        Edits();
        Briefs();
        ToolLimits();
        Catalog();
        Gadgets();
        Tokens();
    }

    private static void Gadgets()
    {
        var d = FlowDefinition.Parse("""
            { "name": "Film", "nodes": [ { "id": "make", "name": "Make" }, { "id": "cut", "name": "Cut" }, { "id": "look", "kind": "user", "name": "Look" } ],
              "links": [ { "from": "make", "to": "cut" }, { "from": "cut", "to": "look" } ],
              "gadgets": [ { "id": "spend", "name": "Spend", "unit": "credits", "steps": ["make", "cut"], "required": true, "limit": 50, "instructions": "Add each cost." },
                           { "id": "done", "name": "Done", "steps": ["make"], "combine": "latest", "atLimit": "goal", "instructions": "Count." } ] }
            """);
        Check(FlowDefinition.Parse(d.ToJson()).ToJson() == d.ToJson() && d.Gadget("spend")!.AtLimit == "pause", "gadgets round-trip, and a limit pauses unless said otherwise");
        Fails(() => FlowDefinition.Parse("""{ "nodes": [ { "name": "A" } ], "gadgets": [ { "id": "x", "name": "X", "steps": ["nope"] } ] }"""), "isn't a step");
        Fails(() => FlowDefinition.Parse("""{ "nodes": [ { "name": "A" }, { "id": "u", "kind": "user" } ], "gadgets": [ { "id": "x", "name": "X", "steps": ["u"] } ] }"""), "no session");
        Fails(() => FlowDefinition.Parse("""{ "nodes": [ { "name": "A" } ], "gadgets": [ { "id": "x", "name": "X", "limit": -1 } ] }"""), "more than 0");

        Refused("""{ "nodes": [ { "name": "A" } ], "gadgets": [ { "id": "x", "kind": "tokens" } ] }""", "'kind' isn't part of it. A gadget has id, name, unit, source, steps");
        Refused("""{ "nodes": [ { "name": "A" } ], "gadgets": [ { "id": "x", "steps": [ { "id": "a" } ] } ] }""", "steps is a list of step ids");
        Refused("""{ "nodes": [ { "name": "A", "tools": { "shell": false } } ] }""", "A step's tools has edit, commands, web");

        var flow = new FlowState { Definition = d };
        var e = new FlowEngine(flow);
        Fails(() => e.Report("make", "spend", 1, null, null, null), "hasn't run yet");
        e.Start("Make a film");
        Check(d.Gadget("spend")!.Value(d, flow.Run) is null, "a gadget nobody reported has no value");
        Check(FlowBrief.For(flow, d.Node("make")!, "C:\\x") is var brief && brief.Contains("- spend: Spend, now 0 of 50 credits. Add each cost.") && brief.Contains("- done: Done"), "a step is told its gadgets");
        Fails(() => e.Finish("make", "done", "made", null, "claude"), "Spend (gadget spend)");
        Check(e.Report("make", "Spend", 20, null, null, "a clip") == "Spend is at 20 of 50 credits.", "a gadget is found by its name, and says where it stands");
        e.Report("make", "spend", 5.5, null, null, null);
        Fails(() => e.Report("make", "spend", 1, 1, null, null), "either add");
        Fails(() => e.Report("make", "spend", null, null, null, null), "either add");
        Fails(() => e.Report("make", "spend", double.NaN, null, null, null), "isn't a number");
        Fails(() => e.Report("make", "spend", null, null, 900, null), "Only the user");
        Fails(() => e.Report("cut", "done", 1, null, null, null), "spend");
        e.Report("make", "done", null, 0, 4, null);
        e.Report("make", "done", null, 3, null, null);
        Check(d.Gadget("done")!.InWords(d, flow.Run) == "3 of 4", "a step sets the goal of a run and counts toward it");
        e.Finish("make", "done", "made", null, "claude");

        e.Report("cut", "spend", null, 10, null, null);
        e.Report("cut", "spend", null, 12, null, null);
        Check(d.Gadget("spend")!.Value(d, flow.Run) == 37.5, "setting a sum replaces only the step's own part");
        e.Effects.Clear();
        Check(e.Report("cut", "spend", 12.5, null, null, null).Contains("finish with what you have") && flow.Run!.State == FlowRun.Paused && flow.Run.Gadget("spend").Holds
            && e.Effects.Single() is { Kind: FlowEffectKind.Limit, Node: "spend" }, "a limit that is reached pauses the run and tells the step and the user");
        e.Report("cut", "spend", 1, null, null, null);
        Check(e.Effects.Count == 1, "the user is told of a limit once");
        Check(FlowBrief.For(flow, d.Node("cut")!, "x").Contains("Don't go over the limit"), "a step is held to a limit");
        e.Continue();
        Check(e.Report("cut", "spend", 1, null, null, null).Contains("go on with your work") && FlowBrief.For(flow, d.Node("cut")!, "x").Contains("let this run go past the limit"), "a step hears that the user lifted the limit");
        Check(flow.Run!.State == FlowRun.Running && !flow.Run.Gadget("spend").Holds, "the user can go on past a limit");
        d.Gadget("spend")!.Limit = 60;
        e.Report(FlowGadget.Session, "spend", 10, null, null, null);
        Check(flow.Run.State == FlowRun.Paused && d.Gadget("spend")!.ByStep(d, flow.Run).Count == 3, "a new limit pauses again, and the workflow's session can report too");

        var back = JsonSerializer.Deserialize<FlowState>(JsonSerializer.Serialize(flow))!;
        Check(back.Run!.Gadget("spend").Holds && back.Definition.Gadget("spend")!.Value(back.Definition, back.Run) == 62 && back.Run.Gadget("spend").Points.Count == 8, "gadgets are saved with the run");
        for (int i = 0; i < 1000; i++) back.Run.Gadget("spend").Add(new(DateTimeOffset.Now, i));
        Check(back.Run.Gadget("spend").Points is { Count: <= FlowReading.MaxPoints } points && points[^1].Value == 999, "a long history is thinned, and keeps its end");
        Check(FlowGadget.Format(1234.5) == "1234.5" && FlowGadget.Format(12_340) == "12.3k" && FlowGadget.Format(1_250_000) == "1.25M" && FlowGadget.Format(999_960) == "1M", "long numbers are shortened");
    }

    private static void Tokens()
    {
        var flow = new FlowState { Definition = FlowTemplates.BuiltIn[0].Definition.Copy() };
        var tokens = new FlowGadget { Id = "tokens", Name = "Tokens", Source = FlowGadget.Tokens, Limit = 1000, AtLimit = FlowGadget.Warn };
        flow.Definition.Gadgets.Add(tokens);
        var e = new FlowEngine(flow);
        e.Start("Build");
        e.MeterFrom("old", new(5000, 9000, 700));
        e.MeterFrom("older", null);
        Check(!e.Meter("build", "older", new(400, 0, 40)) && !e.Meter("build", "old", new(5000, 9000, 700)), "what sessions used before the run doesn't count");
        Check(e.Meter("build", "old", new(5100, 9900, 710)) && e.Meter("build", "older", new(410, 0, 41)) && e.Meter("review", "new", new(200, 50, 20)), "what they use in the run does");
        Check(tokens.Value(flow.Definition, flow.Run) == 341 && flow.Run!.Usage["build"] == new FlowUsage(110, 900, 11), "new input and output count, and cached input is kept apart");
        e.Meter("build", "old", new(100, 0, 10));
        e.Meter("build", "old", new(5100, 9900, 710));
        Check(tokens.Value(flow.Definition, flow.Run) == 341, "a record read again from its start isn't counted twice");
        e.Effects.Clear();
        e.Meter("review", "new", new(900, 50, 120));
        e.Metered();
        Check(e.Effects.Single().Kind == FlowEffectKind.Limit && flow.Run!.State == FlowRun.Running && flow.Run.Gadget("tokens").Points.Count == 1, "a limit that only warns lets the run go on");
        tokens.Steps = ["review"];
        Check(tokens.Value(flow.Definition, flow.Run) == 1020, "a gadget tied to one step counts only that one");
        e.Meter(FlowGadget.Session, "host", new(50, 0, 5));
        tokens.Steps = [];
        Check(tokens.Value(flow.Definition, flow.Run) == 1141, "the workflow's own session counts only when it is chosen");
    }

    private static void Definitions()
    {
        var d = FlowDefinition.Parse("""
            { "name": "Loop", "nodes": [ { "name": "Build it" }, { "id": "check", "kind": "gate", "agent": "codex", "good": "works" } ],
              "links": [ { "from": "build-it", "to": "check" }, { "from": "check", "to": "build-it", "when": "fail" } ] }
            """);
        Check(d.Nodes[0].Id == "build-it" && d.Links[0].MaxPasses is null && d.Links[1].MaxPasses == 3, "a loop without a limit gets one, on the gate's fail link");
        Check(d.Nodes.All(n => n is { X: not null, Y: not null }) && d.Nodes[1].X > d.Nodes[0].X, "steps without a place are laid out in order");
        var again = FlowDefinition.Parse(d.ToJson());
        Check(again.ToJson() == d.ToJson(), "a definition reads back as it was written");

        Refused("""{ "nodes": [ { "id": "a", "agnet": "codex" } ] }""", "agnet");
        Refused("""{ "nodes": [ { "id": "a", "agent": "gpt" } ] }""", "gpt");
        Refused("""{ "nodes": [ { "id": "a" }, { "id": "a" } ] }""", "Two steps");
        Refused("""{ "nodes": [ { "id": "a" }, { "id": "b" } ], "links": [ { "from": "a", "to": "b", "when": "pass" } ] }""", "work step");
        Refused("""{ "nodes": [ { "id": "a" } ], "links": [ { "from": "a", "to": "z" } ] }""", "isn't a step");
        Refused("""{ "nodes": [ { "id": "a", "helpers": ["z"] } ] }""", "no step 'z'");
        Refused("""{ "nodes": [ { "id": "a", "outputs": [ { "name": "x", "type": "blob" } ] } ] }""", "blob");
        Refused("""{ "nodes": [ { "id": "a", "agent": "claude", "effort": "ultra" } ] }""", "efforts");
        Refused("""{ "nodes": [ { "id": "a", "helpers": ["b"] }, { "id": "b", "helpers": ["a"] } ] }""", "Nothing starts");
        var both = FlowDefinition.Parse("""{ "nodes": [ { "id": "a" }, { "id": "b", "kind": "gate" } ], "links": [ { "from": "a", "to": "b", "maxPasses": 2 }, { "from": "b", "to": "a", "when": "fail", "maxPasses": 2 } ] }""");
        Check(both.Starts().Single().Id == "a" && both.IsLoop(both.Links[1]) && !both.IsLoop(both.Links[0]), "with a limit on every link of a loop, only the one that runs back closes it");

        // As saved with a workspace, whose serializer has other settings.
        var state = new WorkspaceState { Flows = new() { [Guid.NewGuid()] = new FlowState { Definition = d } } };
        var engine = new FlowEngine(state.Flows.Values.Single());
        engine.Start("Build a thing");
        engine.Finish("build-it", null, "built", new() { ["anything"] = 1 }, "claude");
        var back = JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.Serialize(state))!.Flows!.Values.Single();
        Check(back.Definition.ToJson() == d.ToJson() && back.Run!.Node("check").State == FlowNodeRun.Working
            && back.Run.Node("check").Inputs.Single().Output["anything"]!.GetValue<int>() == 1, "a workflow and its run are saved with the workspace");
    }

    private static void Templates()
    {
        Check(FlowTemplates.BuiltIn.Count == 6, "the built-in templates load");
        Check(FlowTemplates.BuiltIn.All(t => t.Definition.Gadgets.Count == 0), "gadgets are the user's choice: no template brings any");
        foreach (var t in FlowTemplates.BuiltIn.Where(t => t.Name != "Blank"))
            Check(!t.Definition.Warnings().Any(), $"the template {t.Name} has no warnings: {string.Join(" ", t.Definition.Warnings())}");
        var d = FlowTemplates.Use(FlowTemplates.BuiltIn[0], a => a == AgentKind.Claude, AgentKind.Claude);
        Check(d.Nodes.All(n => n.Agent == "claude") && FlowTemplates.BuiltIn[0].Definition.Node("review")!.Agent == "codex",
            "a template's agents that can't run are replaced in the copy only");
        d.Name = "Mine: build/review?";
        var file = FlowTemplates.Save(d);
        Check(Path.GetDirectoryName(file) == FlowTemplates.Folder && FlowTemplates.Saved().Single().Definition.ToJson() == d.ToJson(), "a saved template comes back");
        File.Delete(file);
    }

    private static void GateLoop()
    {
        var (flow, e) = Start(FlowTemplates.BuiltIn[0].Definition.Copy());
        Took(e, (FlowEffectKind.Begin, "build"));
        Done(e, "build", new() { ["changes"] = new JsonArray("a.cs"), ["checks"] = "ok" });
        Took(e, (FlowEffectKind.Begin, "review"));
        var review = flow.Run!.Node("review");
        Check(review.Inputs.Single() is { Node: "build", Pass: 1 }, "the gate gets the build's result");
        Fails(() => e.Finish("review", null, "fine", null, "codex"), "pass");
        Fails(() => e.Finish("review", "done", "fine", null, "codex"), "pass");
        for (int pass = 1; pass <= 3; pass++)
        {
            e.Finish("review", "fail", $"fix {pass}", new() { ["findings"] = new JsonArray("bug") }, "codex");
            Took(e, (FlowEffectKind.Begin, "build"));
            var build = flow.Run.Node("build");
            Check(build.Passes == pass + 1 && build.Inputs.Single() is { Node: "review", Outcome: "fail" } r && r.Summary == $"fix {pass}", "a failed review goes back to the build");
            Done(e, "build", new() { ["changes"] = new JsonArray("a.cs"), ["checks"] = "ok" });
            Took(e, (FlowEffectKind.Begin, "review"));
        }
        // The fourth fail finds the loop at its limit.
        e.Finish("review", "fail", "still wrong", new() { ["findings"] = new JsonArray("bug") }, "codex");
        Took(e, (FlowEffectKind.AskUser, "review"));
        Check(flow.Run.AtLimit.Single() == "review>build:fail" && flow.Run.Open && flow.Run.Node("build").State == FlowNodeRun.Done, "a loop at its limit waits for the user");
        e.AnswerLimit("review>build:fail", "again");
        Took(e, (FlowEffectKind.Begin, "build"));
        Done(e, "build", new() { ["changes"] = new JsonArray(), ["checks"] = "ok" });
        Took(e, (FlowEffectKind.Begin, "review"));
        e.Finish("review", "pass", "good", new() { ["findings"] = new JsonArray() }, "codex");
        Took(e, (FlowEffectKind.Ended, ""));
        Check(flow.Run.State == FlowRun.Done && FlowEngine.Final(flow).Single() is { Node: "review", Outcome: "pass" }, "the run ends when the gate passes");
        Fails(() => e.Finish("review", "pass", "again", null, "codex"), "isn't running");
    }

    private static void PassedOn()
    {
        var flow = new FlowState { Definition = FlowDefinition.Parse("""
            { "nodes": [ { "id": "write", "outputs": [ { "name": "draft" } ] }, { "id": "check", "kind": "gate" }, { "id": "ok", "kind": "user" },
                         { "id": "print", "inputs": [ { "name": "draft" } ] } ],
              "links": [ { "from": "write", "to": "check" }, { "from": "check", "to": "ok", "when": "pass" }, { "from": "check", "to": "write", "when": "fail" },
                         { "from": "ok", "to": "print", "when": "pass" } ] }
            """) };
        Check(!flow.Definition.Warnings().Any(w => w.Contains("draft")), "an input can come from the work a gate passed on");
        var engine = new FlowEngine(flow);
        engine.Start("Write it");
        engine.Finish("write", null, "first", new() { ["draft"] = "one" }, "claude");
        engine.Finish("check", "fail", "no", null, "codex");
        Check(flow.Run!.Node("write").Inputs.Single().Node == "check", "work sent back comes with the verdict, not with the step's own result");
        engine.Finish("write", null, "second", new() { ["draft"] = "two" }, "claude");
        engine.Finish("check", "pass", "yes", null, "codex");
        Check(flow.Run.Node("ok").Inputs.Select(r => r.Node).SequenceEqual(["check", "write"]), "the user sees the work with the verdict");
        engine.Finish("ok", "pass", "", null, FlowEngine.You);
        Check(flow.Run.Node("print").Inputs.Select(r => r.Node).SequenceEqual(["ok", "check", "write"])
            && flow.Run.Node("print").Inputs[^1].Output["draft"]!.GetValue<string>() == "two", "work passed by two gates reaches the step after them");
    }

    private static void Joins()
    {
        // a feeds b and c; d waits for both. The gate g sends one branch only.
        var (flow, e) = Start(Def("a b c d", "a>b a>c b>d c>d"));
        e.Effects.Clear();
        Done(e, "a");
        Took(e, (FlowEffectKind.Begin, "b"), (FlowEffectKind.Begin, "c"));
        Done(e, "c");
        Check(e.Effects.Count == 0 && flow.Run!.Node("d").Arrived.Count == 1, "a step waits for every result that is still coming");
        Done(e, "b");
        Took(e, (FlowEffectKind.Begin, "d"));
        Check(flow.Run!.Node("d").Inputs.Select(i => i.Node).SequenceEqual(["b", "c"]), "it gets both results");

        var first = Def("a b c d", "a>b a>c b>d c>d");
        first.Node("d")!.StartOnAny = true;
        (flow, e) = Start(first);
        e.Effects.Clear();
        Done(e, "a");
        e.Effects.Clear();
        Done(e, "c");
        Took(e, (FlowEffectKind.Begin, "d"));
        Done(e, "b");
        Check(e.Effects.Count == 0 && flow.Run!.Node("d").Arrived.Count == 1, "a result that arrives during a pass waits for the next one");
        Done(e, "d");
        Took(e, (FlowEffectKind.Begin, "d"));
        Done(e, "d");
        Took(e, (FlowEffectKind.Ended, ""));

        // A branch the gate didn't take must not hold up the step where the branches meet.
        var branch = Def("g! x y z", "g>x:pass g>y:fail x>z y>z");
        (flow, e) = Start(branch);
        e.Finish("g", "pass", "ok", null, "claude");
        e.Effects.Clear();
        Done(e, "x");
        Took(e, (FlowEffectKind.Begin, "z"));
        Check(flow.Run!.Node("y").Passes == 0, "the branch that wasn't taken didn't run");

        // Two waiting steps, one after the other: the later one still waits for the earlier one.
        var chain = Def("g! x y w v", "g>x:pass g>y:fail x>w y>w w>v y>v x>v");
        (flow, e) = Start(chain);
        e.Finish("g", "pass", "ok", null, "claude");
        e.Effects.Clear();
        Done(e, "x");
        Took(e, (FlowEffectKind.Begin, "w"));
        Done(e, "w");
        Took(e, (FlowEffectKind.Begin, "v"));
        Check(flow.Run!.Node("v").Passes == 1, "a step downstream of a waiting one starts once, with everything");

        // A loop back to a step before the fork runs both branches again.
        var loop = Def("a b c g!", "a>b a>c b>g c>g g>a:fail*2");
        (flow, e) = Start(loop);
        Done(e, "a");
        Done(e, "b");
        Done(e, "c");
        e.Finish("g", "fail", "no", null, "claude");
        Check(flow.Run!.Node("a").State == FlowNodeRun.Working, "the loop starts over");
        Done(e, "a");
        Done(e, "b");
        Check(flow.Run.Node("g").State == FlowNodeRun.Done, "the gate waits for both branches again");
        Done(e, "c");
        Check(flow.Run.Node("g") is { State: FlowNodeRun.Working, Passes: 2 } g && g.Inputs.All(i => i.Pass == 2), "and gets the new results of both");
    }

    private static void Limits()
    {
        var go = Def("a g! z", "a>g g>a:fail*1 g>z:pass");
        go.Links[1].AtLimit = "continue";
        var (flow, e) = Start(go);
        Done(e, "a");
        e.Finish("g", "fail", "no", null, "claude");
        Done(e, "a");
        e.Effects.Clear();
        e.Finish("g", "fail", "still no", null, "claude");
        Took(e, (FlowEffectKind.Begin, "z"));
        Check(flow.Run!.Node("z").Inputs is [{ Node: "g", Outcome: "fail" }, { Node: "a", Pass: 2 }], "past the limit the run goes on, and the next step sees the work and that it wasn't passed");

        var stop = Def("a g! z", "a>g g>a:fail*1 g>z:pass");
        stop.Links[1].AtLimit = "stop";
        (flow, e) = Start(stop);
        Done(e, "a");
        e.Finish("g", "fail", "no", null, "claude");
        Done(e, "a");
        e.Finish("g", "fail", "still no", null, "claude");
        Check(flow.Run!.State == FlowRun.Stopped && flow.Run.Log[^1].Text.Contains("limit of 1"), "a loop can stop the run at its limit");
    }

    private static void OutputForm()
    {
        var folder = Path.GetTempPath();
        var file = Path.Combine(folder, $"agmen-flow-{Guid.NewGuid():N}.md");
        File.WriteAllText(file, "x");
        try
        {
            var node = new FlowNode
            {
                Id = "n", Outputs = [new() { Name = "Score", Type = "number" }, new() { Name = "ok", Type = "yesno" }, new() { Name = "items", Type = "list" },
                    new() { Name = "doc", Type = "file" }, new() { Name = "note", Required = false }],
            };
            var good = FlowEngine.CheckOutput(node, new() { ["score"] = "7.5", ["ok"] = "yes", ["items"] = new JsonArray(1, 2), ["doc"] = Path.GetFileName(file) }, folder);
            Check(good["Score"]!.GetValue<double>() == 7.5 && good["ok"]!.GetValue<bool>() && good["doc"]!.GetValue<string>() == file && !good.ContainsKey("note"),
                "output in the right form is taken, under the names the step gives");
            Fails(() => FlowEngine.CheckOutput(node, new() { ["score"] = "high", ["items"] = "a, b", ["doc"] = "missing.md", ["extra"] = 1 }, folder),
                "'Score' must be a number", "'ok' is missing", "'items' must be a list", "'doc' must be the path", "'extra' isn't in this step's output");
        }
        finally { File.Delete(file); }
        var (flow, e) = Start(FlowTemplates.BuiltIn[0].Definition.Copy());
        Fails(() => e.Finish("build", "done", "built", new(), "claude"), "'changes' is missing");
        Check(flow.Run!.Node("build").State == FlowNodeRun.Working, "a refused result leaves the step at work");
    }

    private static void Helpers()
    {
        var d = Def("a h", "");
        d.Node("a")!.Helpers = ["h"];
        Check(d.Starts().Single().Id == "a", "a helper doesn't start by itself");
        var (flow, e) = Start(d);
        e.Effects.Clear();
        Fails(() => e.Ask("a", "nobody", "x"), "Your helpers are h");
        e.Ask("a", "H", "Look at this.");
        Took(e, (FlowEffectKind.Begin, "h"));
        e.TurnEnded("a");
        Check(e.Effects.Count == 0, "a step that waits for its helper isn't reminded");
        e.Ask("a", "h", "And this.");
        e.Finish("h", "done", "first", null, "codex");
        Check(e.Effects[0] is { Kind: FlowEffectKind.Answer, Node: "a", Result.Summary: "first" } && e.Effects[1] is { Kind: FlowEffectKind.Begin, Node: "h" },
            "the answer goes to the step that asked, and the next request starts");
        e.Effects.Clear();
        e.Finish("h", "done", "second", null, "codex");
        Took(e, (FlowEffectKind.Answer, "a"));
        Check(flow.Run!.Open, "the run goes on while the step that asked works");
        for (int i = 0; i < FlowEngine.MaxAsks - 2; i++) { e.Ask("a", "h", "more"); e.Finish("h", "done", "x", null, "codex"); }
        Fails(() => e.Ask("a", "h", "more"), "which is the most");
        Done(e, "a");
        Check(flow.Run.State == FlowRun.Done && FlowEngine.Final(flow).Single().Node == "a", "a helper's answer isn't the run's result");

        var two = Def("a b", "a>b");
        two.Node("a")!.Helpers = ["b"];
        two.Node("b")!.Helpers = ["a"];
        (_, e) = Start(two);
        e.Ask("a", "b", "x");
        Fails(() => e.Ask("b", "a", "y"), "waiting for you");
    }

    private static void StallsAndAttention()
    {
        var (flow, e) = Start(Def("a b", "a>b"));
        e.Effects.Clear();
        e.TurnEnded("a");
        Took(e, (FlowEffectKind.Remind, "a"));
        e.TurnEnded("a");
        Took(e, (FlowEffectKind.AskUser, "a"));
        Check(flow.Run!.Node("a").State == FlowNodeRun.Attention, "a step that stops twice without a result needs the user");
        Done(e, "a");
        Took(e, (FlowEffectKind.Begin, "b"));
        e.Finish("b", "blocked", "no access", null, "claude");
        Check(flow.Run.Node("b") is { State: FlowNodeRun.Attention, Note: "no access" } && flow.Run.Node("b").Results.Count == 0, "a blocked step waits");
        e.Effects.Clear();
        e.RunFrom("b");
        Took(e, (FlowEffectKind.Begin, "b"));
        Check(flow.Run.Node("b").Passes == 1, "doing a pass again doesn't count as another");
        e.Finish("b", null, "", null, FlowEngine.You);
        Check(flow.Run.State == FlowRun.Done, "the user can finish a step");
        e.Effects.Clear();
        e.RunFrom("b");
        Check(flow.Run is { State: FlowRun.Running, EndedAt: null } && flow.Run.Node("b") is { Passes: 2 } b && b.Inputs.Single().Node == "a", "a finished run goes on from a step");
    }

    private static void PauseRestartStop()
    {
        var (flow, e) = Start(Def("a b", "a>b"));
        e.Pause();
        e.Effects.Clear();
        Done(e, "a");
        Check(e.Effects.Count == 0 && flow.Run!.Node("b").State == FlowNodeRun.Held, "a paused run starts nothing");
        Fails(() => e.Finish("b", null, "x", null, "claude"), "no work under way");
        e.Continue();
        Took(e, (FlowEffectKind.Begin, "b"));
        e.AfterRestart();
        Check(flow.Run!.State == FlowRun.Paused && flow.Run.Node("b").State == FlowNodeRun.Held, "after a restart the run waits");
        e.Continue();
        Took(e, (FlowEffectKind.Begin, "b"));
        e.Stop();
        Check(flow.Run.State == FlowRun.Stopped && !flow.Run.Busy, "a stopped run has nothing under way");
        var old = flow.Run;
        e.Start("again");
        Check(flow.Run != old && flow.Run.Node("a").Passes == 1, "a new run starts clean");
        Fails(() => e.Start("twice"), "already running");
    }

    private static void Edits()
    {
        var (flow, e) = Start(Def("a b c", "a>b b>c"));
        Done(e, "a");
        e.Effects.Clear();
        flow.Definition = Def("a c", "a>c");
        e.Reconcile();
        Check(!flow.Run!.Nodes.ContainsKey("b") && flow.Run.State == FlowRun.Done, "removing the step at work ends a run with nothing left to do");
        e.Effects.Clear();
        e.RunFrom("c");
        Check(flow.Run.Node("c").Inputs.Single().Node == "a", "the new link is followed");
        flow.Definition.Node("c")!.Kind = FlowNode.User;
        e.Effects.Clear();
        e.Reconcile();
        Took(e, (FlowEffectKind.AskUser, "c"));
        e.Finish("c", "pass", "", null, FlowEngine.You);
        Check(flow.Run.State == FlowRun.Done, "a step that became the user's decision can be decided");
    }

    private static void Briefs()
    {
        var (flow, e) = Start(FlowTemplates.BuiltIn[0].Definition.Copy());
        Done(e, "build", new() { ["changes"] = new JsonArray("parser.cs: handles empty input"), ["checks"] = "42 passed" });
        e.Finish("review", "fail", "Tabs still break it.", new() { ["findings"] = new JsonArray("parser.cs:12 splits on spaces only") }, "codex");
        var brief = FlowBrief.For(flow, flow.Definition.Node("build")!, @"C:\work");
        foreach (var part in new[] { "# Your step: Build", "pass 2", "Make the parser robust", "fix each point", "From Review, which sent the work back",
                     "Tabs still break it.", "parser.cs:12 splits on spaces only", "What you handed back last time", "42 passed", "outcome: done", "changes: a list", "start other sessions" })
            Check(brief.Contains(part), $"the brief says '{part}':\n{brief}");
        var gate = FlowBrief.For(flow, flow.Definition.Node("review")!, @"C:\work");
        Check(gate.Contains("no work under way") && gate.Contains("pass when the work meets") && gate.Contains("change or delete files"), "a gate's brief says how to judge, and its limits");
        Check(FlowBrief.Kick(flow.Definition, flow.Definition.Node("build")!, flow.Run!.Node("build")) is var kick && kick.StartsWith(FlowBrief.Tag) && !kick.Contains('\n'), "the typed message is one line");
    }

    private static void ToolLimits()
    {
        var strict = new FlowTools { Edit = false, Commands = false, Web = false, Servers = [] };
        var claude = FlowLimits.Claude(strict).ToList();
        Check(claude[0] == "--disallowedTools" && new[] { "Edit", "Write", "Bash", "WebSearch", "Agent", "mcp__agmen__spawn_child" }.All(t => claude[1].Split(',').Contains(t))
            && claude[^1] == "--strict-mcp-config", "Claude Code's limits go on its command line");
        Check(!FlowLimits.Claude(new() { Children = true }).Any() && FlowLimits.InWords(new() { Children = true }) == "", "no limits, no arguments");
        var codex = FlowLimits.Codex(new AgentLaunch("gpt-6", null, "full-access"), strict).ToList();
        Check(!codex.Contains("--dangerously-bypass-approvals-and-sandbox") && codex.SkipWhile(a => a != "-s").Skip(1).First() == "read-only"
            && codex.SkipWhile(a => a != "-a").Skip(1).First() == "never" && codex.Contains("gpt-6") && codex.Contains("shell_tool"), "a reader in Codex never gets full access");
        Check(new[] { "agents.enabled=false", "web_search='disabled'", "plugins", "apps" }.All(codex.Contains), "nor subagents, the web, or the servers of Codex's plugins and apps");
        Check(FlowLimits.Codex(new AgentLaunch(null, null, "full-access"), new() { Children = true }).SequenceEqual(["--dangerously-bypass-approvals-and-sandbox"]),
            "a step never gets other permissions than the user's setting");
    }

    private static void Catalog()
    {
        var none = McpTools.Features.None;
        var node = new McpTools.Features(false, false, Node: true);
        Check(McpTools.Allowed("tab", "update_gadget", node) && McpTools.Allowed("tab", "update_gadget", none), "steps and the workflow's session can update gadgets");
        foreach (var t in McpTools.NodeOnly) Check(McpTools.Allowed("tab", t, node) && !McpTools.Allowed("tab", t, none) && !McpTools.Allowed("primary", t, none), $"{t} is only for a step's session");
        foreach (var t in new[] { "set_workflow", "run_workflow" }) Check(McpTools.Allowed("tab", t, none) && McpTools.Allowed("primary", t, none) && !McpTools.Allowed("tab", t, node), $"{t} isn't for steps");
        Check(McpTools.Allowed("tab", "spawn_child", node) && !McpTools.Allowed("tab", "spawn_child", node with { Children = false }), "a step sees spawn_child only when it may use it");
        Check(McpTools.Allowed("tab", "get_workflow", node) && !McpTools.Allowed("none", "get_workflow", none), "a step can read its workflow");
    }

    // ------------------------------------------------------------ helpers

    /// <summary>"a b g!" names steps, ! for a gate; "a>b g>a:fail*2" names links, with their condition and limit.</summary>
    private static FlowDefinition Def(string nodes, string links)
    {
        var d = new FlowDefinition
        {
            Name = "Test",
            Nodes = nodes.Split(' ').Select(n => new FlowNode { Id = n.TrimEnd('!'), Name = n.TrimEnd('!').ToUpperInvariant(), Kind = n.EndsWith('!') ? FlowNode.Gate : FlowNode.Work }).ToList(),
            Links = links.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(l =>
            {
                var limit = l.Split('*');
                var when = limit[0].Split(':');
                var ends = when[0].Split('>');
                return new FlowLink { From = ends[0], To = ends[1], When = when.Length > 1 ? when[1] : FlowLink.Always, MaxPasses = limit.Length > 1 ? int.Parse(limit[1]) : null };
            }).ToList(),
        };
        d.Tidy();
        d.Check();
        return d;
    }

    private static (FlowState, FlowEngine) Start(FlowDefinition d)
    {
        var flow = new FlowState { Definition = d };
        var now = DateTimeOffset.Now;
        var e = new FlowEngine(flow, () => now = now.AddSeconds(1));
        e.Start("Make the parser robust");
        return (flow, e);
    }

    private static void Done(FlowEngine e, string node, JsonObject? output = null) => e.Finish(node, "done", $"{node} is done", output, "claude");

    private static void Took(FlowEngine e, params (FlowEffectKind Kind, string Node)[] expected)
    {
        var got = e.Effects.Select(x => (x.Kind, x.Node)).ToList();
        Check(got.SequenceEqual(expected), $"expected {string.Join(", ", expected)} but got {string.Join(", ", got)}");
        e.Effects.Clear();
    }

    private static void Refused(string json, string because)
    {
        try { FlowDefinition.Parse(json); }
        catch (FlowError e) when (e.Message.Contains(because)) { return; }
        catch (FlowError e) { throw new Exception($"Workflow check failed: refused for another reason than '{because}': {e.Message}"); }
        throw new Exception($"Workflow check failed: took a definition it should refuse for '{because}'.");
    }

    private static void Fails(Action action, params string[] because)
    {
        try { action(); }
        catch (FlowError e) when (because.All(e.Message.Contains)) { return; }
        catch (FlowError e) { throw new Exception($"Workflow check failed: expected '{string.Join("', '", because)}' but got: {e.Message}"); }
        throw new Exception($"Workflow check failed: expected a refusal for '{because[0]}'.");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("Workflow check failed: " + what);
    }
}
