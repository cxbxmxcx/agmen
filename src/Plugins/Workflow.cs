using System.Text;

namespace Agmen.Plugins;

/// <summary>How one session's part of a stage stands, as it last reported it.</summary>
public sealed record StageReport(string State, string? Note, DateTimeOffset At);

/// <summary>The user's answer at an approval stage, and the session whose result they chose.</summary>
public sealed record WorkflowApproval(DateTimeOffset At, string? Choice);

/// <summary>One session taking part in the workflow: the primary, or a child with a role.</summary>
public sealed class WorkflowLane
{
    public Guid TabId { get; set; }
    public string Name { get; set; } = "";
    public string Agent { get; set; } = "";
    /// <summary>The plugin role, or "primary".</summary>
    public string Role { get; set; } = "";
    public string Folder { get; set; } = "";
    public Dictionary<string, StageReport> Reports { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A run of the workspace plugin's workflow, saved with the workspace.</summary>
public sealed class WorkflowRun
{
    public string Plugin { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public string Stage { get; set; } = "";
    public Dictionary<string, WorkflowApproval> Approvals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WorkflowLane> Lanes { get; set; } = new();
    /// <summary>Worktrees made for this run, and the commit each started from.</summary>
    public Dictionary<string, string> Worktrees { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The workflow's rules. The primary moves the run from stage to stage and each session reports
/// its part; the only thing Agmen holds firm is that an approval stage waits for the user.
/// </summary>
public static class Workflow
{
    public static readonly string[] States = ["working", "done", "failed", "blocked"];

    public static WorkflowRun Start(WorkspacePlugin plugin, string title, DateTimeOffset now)
    {
        title = title.Trim();
        if (title.Length == 0) throw new PluginError("Give the run a title: what it's for, in a few words.");
        return new WorkflowRun { Plugin = plugin.Id, Title = Clip(title, 120), StartedAt = now, Stage = plugin.Stages[0].Id };
    }

    /// <summary>The approval stage before <paramref name="target"/> that the user hasn't approved yet, if any.</summary>
    public static PluginStage? WaitingApproval(WorkspacePlugin plugin, WorkflowRun run, string target)
    {
        int to = plugin.StageIndex(target);
        return plugin.Stages.Take(Math.Max(0, to)).FirstOrDefault(s => s.WaitsForUser && !run.Approvals.ContainsKey(s.Id));
    }

    public static void Advance(WorkspacePlugin plugin, WorkflowRun run, string stageId)
    {
        var stage = plugin.Stage(stageId) ?? throw new PluginError($"The workflow has no stage '{stageId}'. Its stages: {string.Join(", ", plugin.Stages.Select(s => s.Id))}.");
        if (WaitingApproval(plugin, run, stage.Id) is { } gate)
            throw new PluginError($"The stage '{gate.Name}' needs the user's approval first. Ask them to approve it in Agmen's Workflow tab; Agmen tells you when they do.");
        run.Stage = stage.Id;
    }

    public static WorkflowLane Lane(WorkflowRun run, Guid tabId, string name, string agent, string role, string folder)
    {
        // A name belongs to the session that has it now: the user chooses a result by it.
        if (run.Lanes.FirstOrDefault(l => l.TabId != tabId && l.Name == name) is { } earlier)
        {
            int n = 1;
            string free;
            do free = $"{name} (earlier{(n == 1 ? "" : $" {n}")})"; while (n++ > 0 && run.Lanes.Any(l => l.Name == free));
            earlier.Name = free;
            foreach (var (stage, approval) in run.Approvals.Where(a => a.Value.Choice == name).ToList())
                run.Approvals[stage] = approval with { Choice = free };
        }
        var lane = run.Lanes.FirstOrDefault(l => l.TabId == tabId);
        if (lane is null) run.Lanes.Add(lane = new WorkflowLane { TabId = tabId, Role = role });
        lane.Name = name;
        lane.Agent = agent;
        lane.Folder = folder;
        if (role.Length > 0) lane.Role = role;
        return lane;
    }

    public static void Report(WorkspacePlugin plugin, WorkflowRun run, WorkflowLane lane, string? stageId, string state, string? note, DateTimeOffset now)
    {
        var stage = string.IsNullOrWhiteSpace(stageId) ? plugin.Stage(run.Stage) : plugin.Stage(stageId);
        if (stage is null) throw new PluginError($"The workflow has no stage '{stageId}'.");
        state = state.Trim().ToLowerInvariant();
        if (!States.Contains(state)) throw new PluginError($"state must be one of: {string.Join(", ", States)}.");
        lane.Reports[stage.Id] = new StageReport(state, string.IsNullOrWhiteSpace(note) ? null : Clip(note.Trim(), 300), now);
    }

    /// <summary>
    /// Whether every session with the stage's role has finished its part, as done or failed. One
    /// whose tab <paramref name="isOpen"/> says is closed has no part in it any more.
    /// </summary>
    public static bool StageFinished(WorkspacePlugin plugin, WorkflowRun run, string stageId, Func<Guid, bool> isOpen)
    {
        if (plugin.Stage(stageId) is not { Role: { } role } stage) return false;
        var lanes = run.Lanes.Where(l => l.Role == role).ToList();
        return lanes.Any(l => Finished(l, stage.Id)) && lanes.All(l => Finished(l, stage.Id) || !isOpen(l.TabId));
    }

    /// <summary>Whether a session has reported its part of a stage done or failed.</summary>
    public static bool Finished(WorkflowLane lane, string stageId) =>
        lane.Reports.TryGetValue(stageId, out var report) && report.State is "done" or "failed";

    /// <summary>Whose result the user can choose: everyone but the primary, without a session that was closed before it finished anything.</summary>
    public static IEnumerable<WorkflowLane> Choices(WorkflowRun run, Func<Guid, bool> isOpen) =>
        run.Lanes.Where(l => l.Role != "primary" && (isOpen(l.TabId) || l.Reports.Values.Any(r => r.State == "done")));

    /// <summary>
    /// True when the run's current stage waits on the user now: an approval stage as soon as the
    /// run reaches it, a gated stage once its work is done (the primary's report, or every session in its role).
    /// </summary>
    public static bool AwaitsUser(WorkspacePlugin plugin, WorkflowRun run, Func<Guid, bool> isOpen)
    {
        if (plugin.Stage(run.Stage) is not { WaitsForUser: true } stage || run.Approvals.ContainsKey(stage.Id)) return false;
        if (stage.Approval) return true;
        return stage.Role is null
            ? run.Lanes.Any(l => l.Role == "primary" && l.Reports.TryGetValue(stage.Id, out var r) && r.State == "done")
            : StageFinished(plugin, run, stage.Id, isOpen);
    }

    public static void Approve(WorkspacePlugin plugin, WorkflowRun run, string stageId, string? choice, DateTimeOffset now)
    {
        var stage = plugin.Stage(stageId) ?? throw new PluginError($"The workflow has no stage '{stageId}'.");
        if (!stage.WaitsForUser) throw new PluginError($"'{stage.Name}' doesn't wait for the user's approval.");
        if (stage.Choose && run.Lanes.All(l => l.Name != choice)) throw new PluginError($"Choose one of the sessions in the run.");
        run.Approvals[stage.Id] = new WorkflowApproval(now, stage.Choose ? choice : null);
    }

    /// <summary>The run as text, for workflow_status.</summary>
    public static string Describe(WorkspacePlugin plugin, WorkflowRun? run, Func<Guid, bool> isOpen)
    {
        var text = new StringBuilder();
        text.AppendLine($"Plugin: {plugin.Name}{(plugin.Version.Length > 0 ? " " + plugin.Version : "")}");
        if (run is null)
        {
            text.AppendLine("No run has started. The primary starts one with start_workflow.");
            text.AppendLine("Stages: " + string.Join(" → ", plugin.Stages.Select(s => s.Name)));
            return text.ToString().TrimEnd();
        }
        text.AppendLine($"Run: {run.Title} (started {run.StartedAt.LocalDateTime:g})");
        foreach (var stage in plugin.Stages)
        {
            var marker = stage.Id == run.Stage ? "▶" : plugin.StageIndex(stage.Id) < plugin.StageIndex(run.Stage) ? "✓" : "·";
            var who = stage.Role is { } r ? $" [{plugin.Role(r)?.Name ?? r}]" : stage.Approval ? " [user]" : " [primary]";
            text.Append($"{marker} {stage.Id}: {stage.Name}{who}");
            if (stage.Gate.Length > 0) text.Append($" — gate: {stage.Gate}");
            if (stage.WaitsForUser)
                text.Append(run.Approvals.TryGetValue(stage.Id, out var a)
                    ? $" — approved{(a.Choice is null ? "" : $", chose {a.Choice}")}" : " — needs the user's approval");
            text.AppendLine();
            foreach (var lane in run.Lanes)
            {
                // At the current stage, who hasn't reported matters too.
                bool gone = lane.Role != "primary" && !isOpen(lane.TabId) && !Finished(lane, stage.Id);
                if (lane.Reports.TryGetValue(stage.Id, out var report))
                    text.AppendLine($"    {lane.Name} ({lane.Agent}): {report.State}{(report.Note is null ? "" : " — " + report.Note)}{(gone ? " (its session was closed)" : "")}");
                else if (stage.Id == run.Stage && stage.Role is { } role && lane.Role == role)
                    text.AppendLine($"    {lane.Name} ({lane.Agent}): {(gone ? "its session was closed" : "no report yet")}");
            }
        }
        return text.ToString().TrimEnd();
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
