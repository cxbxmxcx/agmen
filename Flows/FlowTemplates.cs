using System.IO;
using System.Text.RegularExpressions;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Flows;

/// <summary>A workflow to start from: one that comes with Agmen, or one the user saved.</summary>
internal sealed record FlowTemplate(string Name, string Description, FlowDefinition Definition, string? File = null);

/// <summary>
/// The workflows on the template menu. Saved ones are JSON files in the workflows folder of this
/// Agmen's data, shared by its workspaces, so they can be copied, edited and passed on.
/// </summary>
internal static class FlowTemplates
{
    internal static string Folder => Path.Combine(AppPaths.FamilyDir, "workflows");

    internal static List<FlowTemplate> Saved()
    {
        var list = new List<FlowTemplate>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json").Order(StringComparer.CurrentCultureIgnoreCase))
        {
            try
            {
                var definition = FlowDefinition.Parse(File.ReadAllText(file));
                list.Add(new(definition.Name, definition.Description, definition, file));
            }
            catch (Exception e) when (e is FlowError or IOException or UnauthorizedAccessException)
            {
                Log.Write($"workflow template {Path.GetFileName(file)} can't be read: {e.Message}");
            }
        }
        return list;
    }

    internal static string FileFor(string name)
    {
        var stem = Regex.Replace(name.Trim(), @"[^\p{L}\p{Nd} ._-]+", "").Trim(' ', '.');
        return Path.Combine(Folder, (stem.Length == 0 ? "workflow" : stem.Length > 60 ? stem[..60].Trim() : stem) + ".json");
    }

    /// <summary>Save a workflow as a template. One with the same name is replaced.</summary>
    internal static string Save(FlowDefinition definition)
    {
        definition.Check();
        Directory.CreateDirectory(Folder);
        var file = FileFor(definition.Name);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, definition.ToJson());
        File.Move(tmp, file, overwrite: true);
        return file;
    }

    /// <summary>A template's own copy, with agents this computer can't run here replaced by one it can.</summary>
    internal static FlowDefinition Use(FlowTemplate template, Func<AgentKind, bool> canRun, AgentKind otherwise)
    {
        var copy = template.Definition.Copy();
        copy.Tidy();
        foreach (var n in copy.Nodes.Where(n => n.IsSession && !canRun(n.AgentKind)))
            (n.Agent, n.Model, n.Effort) = (AgentProfiles.Id(otherwise), null, null);
        return copy;
    }

    // ------------------------------------------------------------ the ones that come with Agmen

    internal static IReadOnlyList<FlowTemplate> BuiltIn { get; } = [BuildAndReview(), PlanBuildReview(), DraftAndCritique(), CompareTwo(), Blank()];

    private static FlowTemplate Of(string name, string description, List<FlowNode> nodes, List<FlowLink> links)
    {
        var definition = new FlowDefinition { Name = name, Description = description, Nodes = nodes, Links = links };
        definition.Tidy();
        definition.Check();
        return new(name, description, definition);
    }

    private static FlowTools ReadOnly(bool commands = true) => new() { Edit = false, Commands = commands, Web = false };

    private static FlowTemplate BuildAndReview() => Of("Build and review",
        "One session builds, another reviews. The review sends the work back until it is good enough, at most 3 times.",
        [
            new()
            {
                Id = "build", Name = "Build", Agent = "claude",
                Instructions = "Do the task in this folder. Keep the change as small as the task allows. Run what checks there are before you hand it over.\n"
                    + "When a review sends your work back, fix each point it names and say how you fixed it.",
                Good = "The task is done as asked, the project builds, and its tests pass.",
                Output = "The finished change, in the folder.",
                Outputs =
                [
                    new() { Name = "changes", Type = "list", Description = "each file you changed, with what changed in it" },
                    new() { Name = "checks", Description = "the checks you ran and their results" },
                ],
            },
            new()
            {
                Id = "review", Name = "Review", Kind = FlowNode.Gate, Agent = "codex", Fresh = true, Tools = ReadOnly(),
                Instructions = "Review the change against the task. Read the changed files yourself. Look for bugs, cases that were missed, and anything the task asked for that isn't there.",
                Good = "The task is done completely. There is no bug you can name with an input that shows it. The checks passed, and you have reason to believe they cover the change.",
                Inputs =
                [
                    new() { Name = "changes", Type = "list", Description = "the changed files" },
                    new() { Name = "checks", Description = "the checks that ran and their results" },
                ],
                Output = "Your verdict, with the evidence for it.",
                Outputs = [new() { Name = "findings", Type = "list", Description = "each problem: the file and line, what goes wrong, and when. Empty for a pass." }],
            },
        ],
        [
            new() { From = "build", To = "review" },
            new() { From = "review", To = "build", When = FlowLink.Fail, MaxPasses = 3 },
        ]);

    private static FlowTemplate PlanBuildReview() => Of("Plan, build and review",
        "A plan you approve, then a build and review loop, then a short report. The builder can ask the planner while it works.",
        [
            new()
            {
                Id = "plan", Name = "Plan", Agent = "claude", Tools = new() { Edit = false },
                Instructions = "Read what the task touches and plan the work. Name the files to change, the order, the risks, and how to check the result. Don't change anything.\n"
                    + "When the builder asks you something, answer from the plan and the code.",
                Good = "Someone else could carry the plan out without asking what you meant.",
                Output = "A plan short enough to read in two minutes.",
                Outputs =
                [
                    new() { Name = "plan", Description = "the steps, in order" },
                    new() { Name = "acceptance", Type = "list", Description = "what must be true when the work is done, each one checkable" },
                ],
            },
            new() { Id = "approve", Name = "Approve the plan", Kind = FlowNode.User, Instructions = "Read the plan. Approve it, or send it back with what to change." },
            new()
            {
                Id = "build", Name = "Build", Agent = "codex", Helpers = ["plan"],
                Instructions = "Carry out the plan in this folder, and run the checks it names. If a review sent the work back, fix each point.",
                Good = "Every acceptance point is met and every check passes.",
                Output = "The finished change, in the folder.",
                Outputs =
                [
                    new() { Name = "changes", Type = "list", Description = "each file you changed, with what changed in it" },
                    new() { Name = "checks", Description = "the checks you ran and their results" },
                ],
            },
            new()
            {
                Id = "review", Name = "Review", Kind = FlowNode.Gate, Agent = "claude", Fresh = true, Tools = ReadOnly(),
                Instructions = "Check the change against the task and each acceptance point. Read the files yourself and run the checks again.",
                Good = "Every acceptance point is met, and you saw it yourself. There is no bug you can name with an input that shows it.",
                Inputs = [new() { Name = "changes", Type = "list", Description = "the changed files" }],
                Outputs = [new() { Name = "findings", Type = "list", Description = "each problem, with where it is and how to show it. Empty for a pass." }],
            },
            new()
            {
                Id = "report", Name = "Report", Agent = "claude", Tools = ReadOnly(commands: false),
                Instructions = "Write what was done for someone who wasn't there: what changed, how it was checked, and what is left.",
                Outputs = [new() { Name = "report", Description = "at most 200 words" }],
            },
        ],
        [
            new() { From = "plan", To = "approve" },
            new() { From = "approve", To = "plan", When = FlowLink.Fail, MaxPasses = 5 },
            new() { From = "approve", To = "build", When = FlowLink.Pass },
            new() { From = "build", To = "review" },
            new() { From = "review", To = "build", When = FlowLink.Fail, MaxPasses = 3 },
            new() { From = "review", To = "report", When = FlowLink.Pass },
        ]);

    private static FlowTemplate DraftAndCritique() => Of("Draft and critique",
        "A writer drafts, and a critic who hasn't seen the earlier drafts judges each one. It takes the last draft after 3 rounds.",
        [
            new()
            {
                Id = "draft", Name = "Draft", Agent = "claude", Tools = new() { Commands = false },
                Instructions = "Write what the task asks for, and save it as a Markdown file in this folder. On a later pass, change the same file to answer the critique.",
                Good = "It says what the task asks for, for the reader the task names, and nothing else.",
                Outputs = [new() { Name = "draft", Type = "file", Description = "the Markdown file" }],
            },
            new()
            {
                Id = "critique", Name = "Critique", Kind = FlowNode.Gate, Agent = "claude", Fresh = true, Tools = ReadOnly(commands: false),
                Instructions = "Read the draft as its reader would, once, from the top. Quote each passage that is wrong, unclear or not needed, and say what to do about it.",
                Good = "A reader who knows nothing of how it was written understands it in one reading and can act on it. Every claim in it holds.",
                Inputs = [new() { Name = "draft", Type = "file", Description = "the Markdown file to judge" }],
                Outputs = [new() { Name = "score", Type = "number", Description = "0 to 10" }],
            },
        ],
        [
            new() { From = "draft", To = "critique" },
            new() { From = "critique", To = "draft", When = FlowLink.Fail, MaxPasses = 3, AtLimit = "continue" },
        ]);

    private static FlowTemplate CompareTwo() => Of("Two answers and a judge",
        "Two agents answer the same question on their own, at the same time. A third picks the better one, or joins them.",
        [
            new()
            {
                Id = "first", Name = "First answer", Agent = "claude", Tools = new() { Edit = false },
                Instructions = "Answer the task on your own. Give the reasons, and how sure you are of each.",
                Outputs = [new() { Name = "answer", Description = "your answer, with its reasons" }],
            },
            new()
            {
                Id = "second", Name = "Second answer", Agent = "codex", Tools = new() { Edit = false },
                Instructions = "Answer the task on your own. Give the reasons, and how sure you are of each.",
                Outputs = [new() { Name = "answer", Description = "your answer, with its reasons" }],
            },
            new()
            {
                Id = "judge", Name = "Judge", Agent = "claude", Tools = new() { Edit = false },
                Instructions = "Compare the two answers. Check every claim on which they differ. Then give the best answer, taken from one or joined from both, and say what decided it.",
                Good = "The answer holds up where the two disagreed, because you checked it.",
                Inputs = [new() { Name = "answer", Description = "one from each step before you" }],
                Outputs = [new() { Name = "answer", Description = "the final answer" }, new() { Name = "decided", Description = "what decided it" }],
            },
        ],
        [new() { From = "first", To = "judge" }, new() { From = "second", To = "judge" }]);

    private static FlowTemplate Blank() => Of("Blank", "One step to start from.",
        [new() { Id = "step-1", Name = "Step 1", Instructions = "Do the task." }], []);
}
