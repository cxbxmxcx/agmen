using System.Text;
using System.Text.Json.Nodes;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Plugins;
using Agmen.Services;

namespace Agmen.Orchestration;

/// <summary>
/// The tools of a workspace plugin: each session's skills, and the workflow the primary runs.
/// The primary starts the run, moves it from stage to stage and starts children in the plugin's
/// roles; every session reports its part, and the user approves where the plugin asks for it.
/// </summary>
public sealed partial class Orchestrator
{
    // The stages Agmen has already told the primary every session finished, per run.
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);

    private static WorkspacePlugin RequirePlugin() =>
        WorkspaceWindow.ActivePlugin ?? throw new ToolError("This workspace doesn't run a plugin any more.");

    private WorkflowRun RequireRun() =>
        _ws.Run ?? throw new ToolError("No workflow run has started. The primary starts one with start_workflow.");

    /// <summary>Carry out a plugin step, turning what's wrong with it into an answer for the session.</summary>
    private static T Checked<T>(Func<T> step)
    {
        try { return step(); }
        catch (PluginError e) { throw new ToolError(e.Message); }
    }

    /// <summary>The role a child is asked to start in, if any.</summary>
    private static PluginRole? PluginRoleFor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plugin = WorkspaceWindow.ActivePlugin
            ?? throw new ToolError("This workspace doesn't run a plugin, so it has no roles. Leave role out.");
        return plugin.Role(text.Trim())
            ?? throw new ToolError($"{plugin.Name} has no role '{text}'. Its roles: {string.Join(", ", plugin.Roles.Select(r => r.Id))}.");
    }

    /// <summary>What a child in a role is told before its task: its part, its skills, and how to report.</summary>
    private static string RoleBriefing(PluginRole role)
    {
        var plugin = RequirePlugin();
        var text = new StringBuilder($"[Agmen] In this workspace's {plugin.Name} workflow, you are the {role.Name}.");
        if (role.Instructions.Length > 0) text.Append("\n\n").Append(role.Instructions);
        var skills = plugin.SkillsFor(role, primary: false);
        if (skills.Count > 0)
        {
            text.Append("\n\nYour skills, which read_skill loads:");
            foreach (var skill in skills) text.Append($"\n- {skill.Name}: {skill.Description}");
        }
        text.Append("\n\nTell the workflow how your part goes with report_stage: working when you start a stage, then done, failed or blocked, with a one-line note.");
        return text.ToString();
    }

    /// <summary>A child started in a role: its card shows the role, and the current run gives it a lane.</summary>
    private void JoinWorkflow(HostedTab tab, PluginRole role)
    {
        tab.PluginRole = role.Id;
        _ws.ShowRole(tab);
        if (_ws.Run is { } run) Workflow.Lane(run, tab.Id, tab.Title, AgentProfiles.Id(tab.Agent), role.Id, tab.Cwd);
        _ws.WorkflowUpdated();
    }

    private string ListSkills(HostedTab from)
    {
        var plugin = RequirePlugin();
        var role = from.IsPrimary ? null : plugin.Role(from.PluginRole);
        var skills = plugin.SkillsFor(role, from.IsPrimary);
        var text = new StringBuilder();
        text.AppendLine(from.IsPrimary ? $"You run the {plugin.Name} workflow." : role is null
            ? $"This workspace runs {plugin.Name}, but you have no role in its workflow, so it gives you no skills."
            : $"You are the {role.Name} in {plugin.Name}.");
        if (skills.Count > 0)
        {
            text.AppendLine("Your skills (load one with read_skill):");
            foreach (var skill in skills) text.AppendLine($"- {skill.Name}: {skill.Description}");
        }
        if (from.IsPrimary)
        {
            text.AppendLine("Roles you can start children in, with spawn_child's role:");
            foreach (var r in plugin.Roles)
                text.AppendLine($"- {r.Id} ({r.Name})" + (r.Agents.Count == 0 ? "" : $", suits {string.Join(", ", r.Agents.Select(AgentProfiles.Id))}")
                                + (r.Skills.Count == 0 ? "" : $"; skills: {string.Join(", ", r.Skills)}"));
            text.AppendLine("Stages: " + string.Join(" → ", plugin.Stages.Select(s => s.Id)));
        }
        return text.ToString().TrimEnd();
    }

    private string ReadSkill(HostedTab from, JsonObject args)
    {
        var plugin = RequirePlugin();
        var name = Str(args, "name")?.Trim();
        if (string.IsNullOrEmpty(name)) throw new ToolError("Give the skill's name from list_skills.");
        if (!plugin.Skills.TryGetValue(name, out var skill)) throw new ToolError($"{plugin.Name} has no skill '{name}'. list_skills shows yours.");
        // The primary may read every skill, to brief its children; a child reads its own role's.
        if (!from.IsPrimary && plugin.Role(from.PluginRole)?.Skills.Contains(skill.Name) != true)
            throw new ToolError($"'{skill.Name}' isn't one of your role's skills. list_skills shows yours.");
        return Checked(() => WorkspacePlugin.ReadSkillText(skill, Str(args, "file")));
    }

    private string WorkflowStatus() => Workflow.Describe(RequirePlugin(), _ws.Run, _ws.IsOpen);

    private string ReportStage(HostedTab from, JsonObject args)
    {
        var plugin = RequirePlugin();
        var run = RequireRun();
        var state = Str(args, "state") ?? throw new ToolError($"Give a state: {string.Join(", ", Workflow.States)}.");
        var role = from.IsPrimary ? "primary" : from.PluginRole ?? "";
        var lane = Workflow.Lane(run, from.Id, from.Title, AgentProfiles.Id(from.Agent), role, from.Cwd);
        var stageId = Str(args, "stage");
        Checked(() =>
        {
            Workflow.Report(plugin, run, lane, stageId, state, Str(args, "note"), DateTimeOffset.Now);
            return 0;
        });
        var stage = plugin.Stage(string.IsNullOrWhiteSpace(stageId) ? run.Stage : stageId)!;
        Log.Write($"workflow: {from.Title} {state} on {stage.Id}");
        _ws.WorkflowUpdated();

        if (!from.IsPrimary) AnnounceIfFinished(plugin, run, stage);
        // A gated stage asks the user once its work is done: the primary's own report for its stage, or the last of the role's.
        bool workDone = stage.Role is null ? from.IsPrimary && state.Trim().Equals("done", StringComparison.OrdinalIgnoreCase)
                                           : Workflow.StageFinished(plugin, run, stage.Id, _ws.IsOpen);
        if (stage.Gate.Length > 0 && workDone && !run.Approvals.ContainsKey(stage.Id))
        {
            _ws.AskForApproval(stage);
            if (from.IsPrimary)
                return $"Recorded: {state} on '{stage.Name}'. Its gate now waits for the user in the Workflow tab: {stage.Gate} "
                       + "Show them what to approve; Agmen tells you when they do.";
        }
        return $"Recorded: {state} on '{stage.Name}'.";
    }

    /// <summary>The primary drives the workflow, so it hears once when everyone in a stage has finished. Whether it heard now.</summary>
    private bool AnnounceIfFinished(WorkspacePlugin plugin, WorkflowRun run, PluginStage stage)
    {
        if (_ws.Primary is not { IsEnded: false } || !Workflow.StageFinished(plugin, run, stage.Id, _ws.IsOpen)
            || !_announced.Add($"{run.StartedAt:O}/{stage.Id}")) return false;
        var summary = string.Join("; ", run.Lanes.Where(l => l.Role == stage.Role)
            .Select(l => $"{l.Name} {(Workflow.Finished(l, stage.Id) ? l.Reports[stage.Id].State : "was closed by the user")}"));
        _ws.TellPrimary($"[Agmen] Every {plugin.Role(stage.Role)?.Name ?? stage.Role} has finished the '{stage.Name}' stage: {summary}. "
                        + "workflow_status has their notes. Move the workflow on when you're ready.", key: "workflow-stage");
        return true;
    }

    /// <summary>
    /// The user closed a session that took part in the run. If everyone else has finished the
    /// current stage, the stage is over: the primary hears it, or the user is asked for its gate.
    /// Whether the primary heard.
    /// </summary>
    internal bool LaneClosed(WorkspacePlugin plugin, WorkflowRun run)
    {
        _ws.WorkflowUpdated();
        if (plugin.Stage(run.Stage) is not { Role: not null } stage || !AnnounceIfFinished(plugin, run, stage)) return false;
        if (stage.Gate.Length > 0 && !run.Approvals.ContainsKey(stage.Id)) _ws.AskForApproval(stage);
        return true;
    }

    private string StartWorkflow(JsonObject args)
    {
        var plugin = RequirePlugin();
        var run = Checked(() => Workflow.Start(plugin, Str(args, "title") ?? "", DateTimeOffset.Now));
        _ws.StartRun(run);
        Log.Write($"workflow: started '{run.Title}'");
        var first = plugin.Stages[0];
        return $"Started '{run.Title}' at the '{first.Name}' stage. The user follows it in Agmen's Workflow tab. "
               + "Report your own stages with report_stage, start children with spawn_child and a role, and move on with advance_workflow.";
    }

    private string AdvanceWorkflow(JsonObject args)
    {
        var plugin = RequirePlugin();
        var run = RequireRun();
        var target = Str(args, "stage")?.Trim() ?? throw new ToolError("Give the stage's id from workflow_status.");
        Checked(() =>
        {
            Workflow.Advance(plugin, run, target);
            return 0;
        });
        var stage = plugin.Stage(run.Stage)!;
        Log.Write($"workflow: '{run.Title}' moved to {stage.Id}");
        _ws.WorkflowUpdated();
        if (stage.Approval && !run.Approvals.ContainsKey(stage.Id))
        {
            _ws.AskForApproval(stage);
            return $"The workflow is at '{stage.Name}', which waits for the user's approval in the Workflow tab"
                   + (stage.Choose ? ", where they choose whose result to take" : "")
                   + ". Tell them briefly what to compare; Agmen tells you when they decide.";
        }
        var who = stage.Role is { } r ? $"It's work for the {plugin.Role(r)?.Name ?? r} role." : "It's your stage.";
        var gate = stage.Gate.Length == 0 ? ""
            : $" It ends with the user's approval: {stage.Gate} When the work is ready for that, report the stage done; Agmen asks the user, and tells you when they approve.";
        return $"The workflow is at '{stage.Name}'. {who}" + (stage.Description.Length > 0 ? $" {stage.Description}" : "") + gate;
    }

    private async Task<string> CreateWorktreeAsync(JsonObject args)
    {
        await OnUi(() =>
        {
            if (!RequirePlugin().Capabilities.Contains("worktrees")) throw new ToolError("This workspace's plugin doesn't make worktrees.");
            return RequireRun();
        });
        var repo = FolderOf(Str(args, "repo")) ?? throw new ToolError("Give the repository's folder.");
        var name = Str(args, "name")?.Trim() ?? throw new ToolError("Give the worktree a name, such as codex.");
        var made = await Task.Run(() => Checked(() => Worktrees.Create(repo, name)));
        await OnUi(() =>
        {
            if (_ws.Run is { } run)
            {
                run.Worktrees[made.Folder] = made.BaseCommit;
                _ws.WorkflowUpdated();
            }
            return 0;
        });
        Log.Write($"workflow: worktree {made.Folder} on {made.Branch}{(made.Reused ? " (reused)" : "")}");
        return $"{(made.Reused ? "Reused" : "Made")} the worktree {made.Folder} on the new branch {made.Branch}, from commit {made.BaseCommit[..Math.Min(10, made.BaseCommit.Length)]}. "
               + "Start its session there with spawn_child and folder set to that path.";
    }
}
