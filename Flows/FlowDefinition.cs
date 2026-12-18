using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Agmen.Agents;

namespace Agmen.Flows;

/// <summary>A mistake in a workflow, or a step that can't be taken now, in words for whoever made it.</summary>
public sealed class FlowError(string message) : Exception(message);

/// <summary>One named part of what a step takes in or hands back, and the form it has.</summary>
public sealed class FlowField
{
    public string Name { get; set; } = "";
    /// <summary>text, number, yesno, list or file.</summary>
    public string Type { get; set; } = "text";
    public string Description { get; set; } = "";
    public bool Required { get; set; } = true;

    internal static readonly string[] Types = ["text", "number", "yesno", "list", "file"];
}

/// <summary>
/// What a step's session may use. It only ever takes away: the agent's permissions stay the
/// user's own setting. <see cref="FlowLimits"/> turns it into each agent's command line.
/// </summary>
public sealed class FlowTools
{
    public bool Edit { get; set; } = true;
    public bool Commands { get; set; } = true;
    public bool Web { get; set; } = true;
    /// <summary>Whether the session may start sessions or subagents of its own.</summary>
    public bool Children { get; set; }
    /// <summary>The MCP servers it gets, by name; null gives it every one the agent has.</summary>
    public List<string>? Servers { get; set; }
}

/// <summary>A step of a workflow: a child session with its instructions, or a question for the user.</summary>
public sealed class FlowNode
{
    public const string Work = "work", Gate = "gate", User = "user";

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>work does a task; gate judges other steps' work, pass or fail; user waits for the user's decision.</summary>
    public string Kind { get; set; } = Work;
    /// <summary>claude, codex, kimi or antigravity.</summary>
    public string Agent { get; set; } = "claude";
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string Instructions { get; set; } = "";
    /// <summary>What good looks like: what a step aims for, and what a gate measures against.</summary>
    public string Good { get; set; } = "";
    public List<FlowField> Inputs { get; set; } = [];
    /// <summary>The final output in words, beside the named parts in <see cref="Outputs"/>.</summary>
    public string Output { get; set; } = "";
    public List<FlowField> Outputs { get; set; } = [];
    public FlowTools Tools { get; set; } = new();
    /// <summary>The steps it may hand pieces of work to with ask_node, by id.</summary>
    public List<string> Helpers { get; set; } = [];
    /// <summary>On another pass, start a new session that hasn't seen the earlier ones.</summary>
    public bool Fresh { get; set; }
    /// <summary>Start on the first result that arrives instead of waiting for every step before it.</summary>
    public bool StartOnAny { get; set; }
    /// <summary>Its folder: absolute, or relative to the workflow session's folder. None means that folder.</summary>
    public string? Folder { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }

    [JsonIgnore] public bool IsSession => Kind != User;
    /// <summary>Gates and the user's decisions end in pass or fail; work just ends.</summary>
    [JsonIgnore] public bool Judges => Kind is Gate or User;
    [JsonIgnore] public AgentKind AgentKind => AgentProfiles.Parse(Agent) ?? AgentKind.Claude;
}

/// <summary>Where a step's result goes next. A link that closes a loop has a limit, so every loop ends.</summary>
public sealed class FlowLink
{
    public const string Always = "always", Pass = "pass", Fail = "fail";

    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>always, or only when a gate or the user says pass, or fail.</summary>
    public string When { get; set; } = Always;
    /// <summary>How many times a run may take this link; none means no limit, which only a link outside a loop may have.</summary>
    public int? MaxPasses { get; set; }
    /// <summary>Once the limit is reached: ask the user, continue as if it had passed, or stop the run.</summary>
    public string AtLimit { get; set; } = "ask";

    [JsonIgnore] public string Id => $"{From}>{To}:{When}";
}

/// <summary>
/// A workflow a session runs: its steps, each one a child session of any agent, and the links
/// that carry results between them. People edit it in the Workflow tab and agents with
/// set_workflow; both go through <see cref="Check"/>.
/// </summary>
public sealed class FlowDefinition
{
    public const int LongWorkflow = 6, MaxNodes = 24, MaxGadgets = 12, DefaultPasses = 3, MostPasses = 20;

    public string Name { get; set; } = "Workflow";
    public string Description { get; set; } = "";
    public List<FlowNode> Nodes { get; set; } = [];
    public List<FlowLink> Links { get; set; } = [];
    /// <summary>The numbers it keeps track of while it runs.</summary>
    public List<FlowGadget> Gadgets { get; set; } = [];

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public FlowNode? Node(string? id) => Nodes.FirstOrDefault(n => n.Id == id);

    public FlowGadget? Gadget(string? id) => Gadgets.FirstOrDefault(g => g.Id == id);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public FlowDefinition Copy() => JsonSerializer.Deserialize<FlowDefinition>(ToJson(), Json)!;

    /// <summary>Read a definition someone wrote. Unknown properties are errors, so a misspelt one isn't silently dropped.</summary>
    public static FlowDefinition Parse(string json)
    {
        var strict = new JsonSerializerOptions(Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        FlowDefinition definition;
        try { definition = JsonSerializer.Deserialize<FlowDefinition>(json, strict) ?? throw new FlowError("The workflow is empty."); }
        catch (JsonException e) { throw new FlowError(Unreadable(e)); }
        definition.Tidy();
        definition.Check();
        return definition;
    }

    /// <summary>What can't be read and where, with what belongs there: a model may have only an older description of the form.</summary>
    private static string Unreadable(JsonException e)
    {
        var path = e.Path ?? "$";
        var message = Regex.Replace(Regex.Replace(e.Message, @"\s*Path: .*$", "", RegexOptions.Singleline), "The JSON property '([^']+)' could not be mapped.*", "'$1' isn't part of it.");
        var (what, type) = path switch
        {
            _ when path.StartsWith("$.gadgets", StringComparison.Ordinal) => ("A gadget", typeof(FlowGadget)),
            _ when path.StartsWith("$.links", StringComparison.Ordinal) => ("A link", typeof(FlowLink)),
            _ when Regex.IsMatch(path, @"\.tools\b") => ("A step's tools", typeof(FlowTools)),
            _ when Regex.IsMatch(path, @"\.(inputs|outputs)\b") => ("An input or output", typeof(FlowField)),
            _ when path.StartsWith("$.nodes", StringComparison.Ordinal) => ("A step", typeof(FlowNode)),
            _ => ("A workflow", typeof(FlowDefinition)),
        };
        var names = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanWrite).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));
        return $"The workflow can't be read at {path}: {message} {what} has {string.Join(", ", names)}."
               + (type != typeof(FlowGadget) ? "" : $" source is {string.Join(", ", FlowGadget.Sources)}; steps is a list of step ids; combine is sum or latest; "
                   + $"limit is a number, and atLimit is pause, warn or goal, which makes the limit a goal; show is {string.Join(", ", FlowGadget.Shapes)}.");
    }

    // ------------------------------------------------------------ shape

    /// <summary>Whether a link runs back to an earlier step, closing a loop.</summary>
    internal bool IsLoop(FlowLink link) => Loops().Contains(link);

    /// <summary>
    /// The links that run back. Links without a limit lead on; of those with one, each leads on
    /// unless that closes a loop. A gate's fail links, and links to a step listed earlier, are
    /// tried last, so in a loop where every link has a limit it is one of those that runs back.
    /// </summary>
    private HashSet<FlowLink> Loops()
    {
        var on = Links.Where(l => l.MaxPasses is null).ToList();
        var back = new HashSet<FlowLink>();
        foreach (var l in Links.Where(l => l.MaxPasses is not null)
                     .OrderBy(l => l.When == FlowLink.Fail).ThenBy(l => Nodes.FindIndex(n => n.Id == l.From) > Nodes.FindIndex(n => n.Id == l.To)))
            if (Reaches(l.To, l.From, on)) back.Add(l);
            else on.Add(l);
        return back;
    }

    /// <summary>Whether work at one step can lead to another, along any links, or is already there.</summary>
    internal bool Reaches(string from, string to) => Reaches(from, to, Links);

    private static bool Reaches(string from, string to, List<FlowLink> links)
    {
        var seen = new HashSet<string> { from };
        var next = new Stack<string>([from]);
        while (next.TryPop(out var at))
        {
            if (at == to) return true;
            foreach (var l in links) if (l.From == at && seen.Add(l.To)) next.Push(l.To);
        }
        return false;
    }

    internal IEnumerable<FlowLink> Forward(string to)
    {
        var loops = Loops();
        return Links.Where(l => l.To == to && !loops.Contains(l));
    }

    /// <summary>Whether a loop would never end without this link's limit.</summary>
    internal bool NeedsLimit(FlowLink link)
    {
        var limit = link.MaxPasses;
        link.MaxPasses = null;
        try { return UnlimitedLoop() is not null; }
        finally { link.MaxPasses = limit; }
    }

    /// <summary>A step with no links of its own that others call on: it works only when asked.</summary>
    internal bool IsHelperOnly(FlowNode node) =>
        Links.All(l => l.From != node.Id && l.To != node.Id) && Nodes.Any(n => n.Helpers.Contains(node.Id));

    /// <summary>The steps a run starts with.</summary>
    internal List<FlowNode> Starts() => Nodes.Where(n => !Forward(n.Id).Any() && !IsHelperOnly(n)).ToList();

    /// <summary>The steps in the order results flow through them, ignoring loops.</summary>
    internal List<FlowNode> Ordered()
    {
        var done = new List<FlowNode>();
        var left = Nodes.ToList();
        while (left.Count > 0)
        {
            var ready = left.Where(n => Forward(n.Id).All(l => left.All(o => o.Id != l.From))).ToList();
            if (ready.Count == 0) ready = left.ToList();   // an unfinished edit; Check says what's wrong
            done.AddRange(ready);
            left.RemoveAll(ready.Contains);
        }
        return done;
    }

    // ------------------------------------------------------------ checks

    /// <summary>Fill in what a definition left out: ids, names, the limit of a link that closes a loop, and positions.</summary>
    internal void Tidy()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Workflow" : Name.Trim();
        Description ??= "";
        Nodes ??= [];
        Links ??= [];
        Gadgets ??= [];
        foreach (var n in Nodes)
        {
            n.Id = (n.Id ?? "").Trim();
            if (n.Id.Length == 0) n.Id = FreeId(n.Name);
            if (string.IsNullOrWhiteSpace(n.Name)) n.Name = n.Id;
            n.Name = n.Name.Trim();
            n.Kind = (n.Kind ?? FlowNode.Work).Trim().ToLowerInvariant();
            n.Agent = AgentProfiles.Parse(n.Agent ?? "") is { } a ? AgentProfiles.Id(a) : n.Agent ?? "claude";
            n.Model = Blank(n.Model);
            n.Effort = Blank(n.Effort)?.ToLowerInvariant();
            n.Folder = Blank(n.Folder);
            n.Instructions ??= "";
            n.Good ??= "";
            n.Output ??= "";
            n.Inputs ??= [];
            n.Outputs ??= [];
            n.Helpers ??= [];
            n.Tools ??= new();
        }
        foreach (var l in Links)
        {
            l.When = (l.When ?? FlowLink.Always).Trim().ToLowerInvariant();
            l.AtLimit = (l.AtLimit ?? "ask").Trim().ToLowerInvariant();
        }
        foreach (var g in Gadgets)
        {
            g.Id = (g.Id ?? "").Trim();
            if (g.Id.Length == 0) g.Id = FreeId(g.Name, Gadgets.Select(o => o.Id), "gadget");
            g.Name = string.IsNullOrWhiteSpace(g.Name) ? g.Id : g.Name.Trim();
            g.Unit = (g.Unit ?? "").Trim();
            g.Instructions ??= "";
            g.Steps = (g.Steps ?? []).Distinct().ToList();
            g.Source = Word(g.Source, FlowGadget.Updates);
            g.Combine = Word(g.Combine, FlowGadget.Sum);
            g.AtLimit = Word(g.AtLimit, FlowGadget.Pause);
            g.Show = Word(g.Show, "number");
        }
        LimitLoops();
        Place();

        static string Word(string? s, string otherwise) => string.IsNullOrWhiteSpace(s) ? otherwise : s.Trim().ToLowerInvariant();
        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    /// <summary>Give every loop without a limit one, on a link that runs back: a gate's fail link when the loop has one.</summary>
    private void LimitLoops()
    {
        while (UnlimitedLoop() is { } loop)
        {
            var back = loop.FirstOrDefault(l => l.When == FlowLink.Fail)
                       ?? loop.OrderByDescending(l => Index(l.From) - Index(l.To)).First();
            back.MaxPasses = DefaultPasses;
        }

        int Index(string id) => Nodes.FindIndex(n => n.Id == id);
    }

    /// <summary>The links of a loop none of which has a limit, or null when every loop has one.</summary>
    internal List<FlowLink>? UnlimitedLoop()
    {
        var free = Links.Where(l => l.MaxPasses is null).ToList();
        foreach (var start in free)
        {
            var path = new Dictionary<string, FlowLink?> { [start.To] = null };
            var next = new Queue<string>([start.To]);
            while (next.TryDequeue(out var at))
            {
                if (at == start.From)
                {
                    var loop = new List<FlowLink> { start };
                    for (var l = path[at]; l is not null; l = path[l.From]) loop.Add(l);
                    return loop;
                }
                foreach (var l in free) if (l.From == at && path.TryAdd(l.To, l)) next.Enqueue(l.To);
            }
        }
        return null;
    }

    /// <summary>An id made from a name that no step has yet.</summary>
    internal string FreeId(string? name) => FreeId(name, Nodes.Select(n => n.Id), "step");

    internal static string FreeId(string? name, IEnumerable<string> taken, string otherwise)
    {
        var stem = Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (stem.Length > 30) stem = stem[..30].Trim('-');
        if (stem.Length == 0) stem = otherwise;
        var id = stem;
        for (int n = 2; taken.Contains(id); n++) id = $"{stem}-{n}";
        return id;
    }

    /// <summary>Lay out the steps that have no place yet, in columns by how far along they are.</summary>
    internal void Place(bool all = false)
    {
        if (all) foreach (var n in Nodes) n.X = n.Y = null;
        if (Nodes.All(n => n is { X: not null, Y: not null })) return;
        var column = new Dictionary<string, int>();
        foreach (var n in Ordered())
            column[n.Id] = Forward(n.Id).Select(l => column.TryGetValue(l.From, out var c) ? c + 1 : 0).DefaultIfEmpty(0).Max();
        var helpers = Nodes.Where(IsHelperOnly).ToList();
        foreach (var n in helpers)
            column[n.Id] = Nodes.Where(o => o.Helpers.Contains(n.Id) && !helpers.Contains(o)).Select(o => column[o.Id]).DefaultIfEmpty(0).Min();
        foreach (var n in Nodes.Where(n => !helpers.Contains(n)).Concat(helpers).Where(n => n.X is null || n.Y is null))
        {
            double x = 40 + column[n.Id] * 280, y = helpers.Contains(n) ? 230 : 60;
            while (Nodes.Any(o => o != n && o is { X: { } ox, Y: { } oy } && Math.Abs(ox - x) < 220 && Math.Abs(oy - y) < 130)) y += 150;
            (n.X, n.Y) = (x, y);
        }
    }

    /// <summary>Throw what's wrong with the definition, if anything: the first problem, in words.</summary>
    public void Check()
    {
        if (Problems().FirstOrDefault() is { } problem) throw new FlowError(problem);
    }

    /// <summary>Everything that stops this workflow from running.</summary>
    internal IEnumerable<string> Problems()
    {
        if (Nodes.Count > MaxNodes) yield return $"A workflow has at most {MaxNodes} steps.";
        foreach (var n in Nodes)
        {
            if (!Regex.IsMatch(n.Id, "^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$"))
                yield return $"'{n.Id}' can't be a step's id: use letters, digits, dots, dashes and underscores.";
            if (Nodes.Count(o => o.Id == n.Id) > 1) yield return $"Two steps have the id '{n.Id}'.";
            if (n.Kind is not (FlowNode.Work or FlowNode.Gate or FlowNode.User))
                yield return $"{n.Name}: kind is work, gate or user, not '{n.Kind}'.";
            if (n.IsSession)
            {
                if (AgentProfiles.Parse(n.Agent) is not { } agent)
                {
                    yield return $"{n.Name}: agent is claude, codex, kimi or antigravity, not '{n.Agent}'.";
                    continue;
                }
                if (n.Model is not null && !AgentSettings.IsValidModel(n.Model)) yield return $"{n.Name}: '{n.Model}' can't be a model's name.";
                if (n.Effort is not null && !AgentSettings.Efforts(agent).Contains(n.Effort))
                    yield return $"{n.Name}: {AgentProfiles.DisplayName(agent)} takes these efforts: {string.Join(", ", AgentSettings.Efforts(agent))}.";
            }
            foreach (var f in n.Inputs.Concat(n.Outputs))
            {
                if (string.IsNullOrWhiteSpace(f.Name)) yield return $"{n.Name}: an input or output has no name.";
                if (!FlowField.Types.Contains(f.Type)) yield return $"{n.Name}: {f.Name} has the type '{f.Type}'. Use {string.Join(", ", FlowField.Types)}.";
            }
            if (n.Outputs.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                yield return $"{n.Name}: two outputs are called {twice.Key}.";
            foreach (var h in n.Helpers)
            {
                if (h == n.Id) yield return $"{n.Name} can't be its own helper.";
                else if (Node(h) is not { } helper) yield return $"{n.Name}: there is no step '{h}' to help it.";
                else if (!helper.IsSession) yield return $"{n.Name}: {helper.Name} is your decision, not a session that can help.";
            }
        }
        foreach (var l in Links)
        {
            if (Node(l.From) is not { } from || Node(l.To) is null)
            {
                yield return $"A link goes from '{l.From}' to '{l.To}', but one of them isn't a step.";
                continue;
            }
            if (l.From == l.To) yield return $"{from.Name} links to itself. Put a gate after it to send the work back.";
            if (l.When is not (FlowLink.Always or FlowLink.Pass or FlowLink.Fail)) yield return $"A link's when is always, pass or fail, not '{l.When}'.";
            else if (l.When != FlowLink.Always && !from.Judges)
                yield return $"{from.Name} is a work step, so its link can't depend on pass or fail. Only a gate or your decision says that.";
            if (l.MaxPasses is < 1 or > MostPasses) yield return $"A link's limit is 1 to {MostPasses} times.";
            if (l.AtLimit is not ("ask" or "continue" or "stop")) yield return $"At a link's limit the run can ask, continue or stop, not '{l.AtLimit}'.";
            if (Links.Count(o => o.Id == l.Id) > 1) yield return $"Two links go from {from.Name} to {Node(l.To)!.Name} on {l.When}.";
        }
        if (Gadgets.Count > MaxGadgets) yield return $"A workflow has at most {MaxGadgets} gadgets.";
        foreach (var g in Gadgets)
        {
            if (!Regex.IsMatch(g.Id, "^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$"))
                yield return $"'{g.Id}' can't be a gadget's id: use letters, digits, dots, dashes and underscores.";
            if (Gadgets.Count(o => o.Id == g.Id) > 1) yield return $"Two gadgets have the id '{g.Id}'.";
            if (!FlowGadget.Sources.Contains(g.Source)) yield return $"The gadget {g.Name} has the source '{g.Source}'. Use {string.Join(", ", FlowGadget.Sources)}.";
            if (g.Combine is not (FlowGadget.Sum or FlowGadget.Latest)) yield return $"The gadget {g.Name} combines by sum or latest, not '{g.Combine}'.";
            if (g.AtLimit is not (FlowGadget.Pause or FlowGadget.Warn or FlowGadget.Goal)) yield return $"The gadget {g.Name} can pause, warn or be a goal at its limit, not '{g.AtLimit}'.";
            if (!FlowGadget.Shapes.Contains(g.Show)) yield return $"The gadget {g.Name} shows as {string.Join(", ", FlowGadget.Shapes)}, not '{g.Show}'.";
            if (g.Limit is { } limit && !(limit > 0 && double.IsFinite(limit))) yield return $"The limit of the gadget {g.Name} must be more than 0.";
            foreach (var s in g.Steps.Where(s => s != FlowGadget.Session && Node(s) is not { IsSession: true }))
                yield return Node(s) is null ? $"The gadget {g.Name} is tied to '{s}', which isn't a step." : $"The gadget {g.Name} is tied to {Node(s)!.Name}, which has no session.";
        }
        if (UnlimitedLoop() is { } loop)
            yield return $"The loop through {Node(loop[0].From)?.Name} and {Node(loop[0].To)?.Name} never ends. Give one of its links a limit.";
        if (Nodes.Count > 0 && Starts().Count == 0) yield return "Nothing starts this workflow: every step only helps another.";
    }

    /// <summary>What may not work as meant, though the workflow can run.</summary>
    internal IEnumerable<string> Warnings()
    {
        int sessions = Nodes.Count(n => n.IsSession);
        if (sessions > LongWorkflow)
            yield return $"{sessions} steps run a session each, and every one reads its inputs again. Could some of them be one step?";
        foreach (var n in Nodes)
        {
            if (n.IsSession && n.Instructions.Trim().Length == 0) yield return $"{n.Name} has no instructions.";
            if (n.Kind == FlowNode.Gate)
            {
                if (n.Good.Trim().Length == 0) yield return $"{n.Name} is a gate, but nothing says what good looks like.";
                if (Links.All(l => l.From != n.Id || l.When == FlowLink.Pass)) yield return $"When {n.Name} fails the work, it goes nowhere and the run ends.";
            }
            var before = Before(n.Id, [n.Id]).ToList();
            if (before.Count == 0) continue;
            foreach (var input in n.Inputs.Where(i => i.Required))
                if (!before.Any(b => b.Outputs.Any(o => o.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase))))
                    yield return $"{n.Name} expects '{input.Name}', but no step before it hands that over.";
        }

        foreach (var g in Gadgets.Where(g => g.Reported && g.Instructions.Trim().Length == 0))
            yield return $"Nothing says when to update the gadget {g.Name}.";

        // A gate and the user's decision hand on the work they judged with their verdict.
        IEnumerable<FlowNode> Before(string id, HashSet<string> seen) => Links.Where(l => l.To == id).Select(l => Node(l.From)).OfType<FlowNode>()
            .Where(b => seen.Add(b.Id)).ToList().SelectMany(b => b.Judges ? Before(b.Id, seen).Prepend(b) : [b]);
    }
}
