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

    internal static IReadOnlyList<FlowTemplate> BuiltIn { get; } = [BuildAndReview(), PlanBuildReview(), DraftAndCritique(), CompareTwo(), ExplainerVideo(), Blank()];

    private static FlowTemplate Of(string name, string description, List<FlowNode> nodes, List<FlowLink> links, List<FlowGadget>? gadgets = null)
    {
        var definition = new FlowDefinition { Name = name, Description = description, Nodes = nodes, Links = links, Gadgets = gadgets ?? [] };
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

    private static FlowTemplate ExplainerVideo() => Of("Explainer video",
        "Research, script, shot list, narration, shots, edit and checks. You approve the script, the cost and the film. Gadgets follow the spending, the shots and the tokens.",
        [
            new()
            {
                Id = "research", Name = "Research", Agent = "claude",
                Instructions = "Find out what the film has to get right. Use primary sources where there are any, and open each source yourself. Write the facts to research.md in this folder, each with its source.\n"
                    + "Say who the film is for, what they believe before it, and the one thing they should understand after it. Spend no credits.",
                Good = "Every fact has a source that says so. Someone who knows the subject would find nothing wrong.",
                Outputs =
                [
                    new() { Name = "facts", Type = "file", Description = "research.md" },
                    new() { Name = "audience", Description = "who it is for, and what they believe now" },
                    new() { Name = "idea", Description = "the one thing they should understand after it, in a sentence" },
                ],
            },
            new()
            {
                Id = "script", Name = "Script", Agent = "claude",
                Instructions = "Write the narration to script.md: an opening that shows the problem in the first 15 seconds, one idea at a time, a concrete example for each, and an ending the viewer can use. "
                    + "Use only facts from the research. Mark what is on screen beside each paragraph. Keep to the length the task asks for, or 90 seconds when it says nothing, at about 150 words a minute. Spend no credits.\n"
                    + "When it comes back, change what was asked and leave the rest.",
                Good = "It can be read aloud without stumbling, every claim is in the research, and it fits the length.",
                Inputs = [new() { Name = "facts", Type = "file", Description = "the facts with their sources" }, new() { Name = "idea", Description = "the one thing to understand" }],
                Outputs = [new() { Name = "script", Type = "file", Description = "script.md" }, new() { Name = "seconds", Type = "number", Description = "its length read aloud" }],
            },
            new()
            {
                Id = "check-script", Name = "Check the script", Kind = FlowNode.Gate, Agent = "codex", Fresh = true, Tools = new() { Edit = false },
                Instructions = "Read script.md and research.md in this folder. Check each claim against the research. Read it as the viewer: where do you stop following, or stop caring?",
                Good = "Every claim is supported by the research. The first 15 seconds give a reason to stay. Each idea has a concrete example. Nothing needs a word the film hasn't explained. The length is right.",
                Inputs = [new() { Name = "script", Type = "file", Description = "the script" }],
                Outputs = [new() { Name = "findings", Type = "list", Description = "each problem, with the words it is about. Empty for a pass." }],
            },
            new() { Id = "approve-script", Name = "Approve the script", Kind = FlowNode.User, Instructions = "Read script.md. Approve it, or send it back with what to change. Nothing has been spent yet." },
            new()
            {
                Id = "shot-list", Name = "Shot list", Agent = "claude",
                Instructions = "Plan every shot in shots.md: its number, the words it runs under, its seconds, what is seen, and how it is made. Take the cheapest way that shows the idea: a screenshot, a recording, or a diagram or animation drawn with code before a generated picture, and a picture before generated video.\n"
                    + "Look at which tools and services you can use here, and look up their present prices. Estimate the cost of each shot, of the narration and of any music. Make nothing yet and spend no credits.",
                Good = "Someone else could make each shot from its line. Every price was looked up, not remembered.",
                Outputs =
                [
                    new() { Name = "shots", Type = "file", Description = "shots.md" },
                    new() { Name = "count", Type = "number", Description = "how many shots" },
                    new() { Name = "cost", Type = "number", Description = "the estimate for everything, in credits" },
                    new() { Name = "services", Type = "list", Description = "each paid service, what it makes and what that costs" },
                ],
            },
            new()
            {
                Id = "approve-cost", Name = "Approve the cost", Kind = FlowNode.User,
                Instructions = "Read shots.md and the estimate. Check the limit on the gadget Credits spent: the run pauses there. Approve, and the next steps may spend up to it. Or send it back with what to change.",
            },
            new()
            {
                Id = "narration", Name = "Narration", Agent = "claude",
                Instructions = "Make the narration from script.md, word for word, in the folder audio. Listen to it through a transcript: every word must be there and said right. Measure when each shot's words start and end, and write that to audio/timing.md.\n"
                    + "Spend only on what shots.md names. When another step asks for a repair, make only that.",
                Good = "The transcript matches the script, and the timing is measured on the file.",
                Outputs = [new() { Name = "narration", Type = "file", Description = "the finished audio file" }, new() { Name = "timing", Type = "file", Description = "audio/timing.md" }],
            },
            new()
            {
                Id = "make-shots", Name = "Make the shots", Agent = "claude",
                Instructions = "Make each shot of shots.md in the folder shots, as long as its words in the timing. Make the ones that cost nothing first. Look at every result yourself, a video through several of its frames, before you count it as done.\n"
                    + "Spend only on what shots.md names. Make a paid shot again at most once, and then say what is still wrong with it. When another step asks for a repair, make only that.",
                Good = "Every shot shows what its line says, has no garbled text, and fits its time.",
                Inputs = [new() { Name = "shots", Type = "file", Description = "the shot list" }, new() { Name = "timing", Type = "file", Description = "when each shot's words are said" }],
                Outputs = [new() { Name = "clips", Type = "list", Description = "each shot's number and file, in order" }, new() { Name = "weak", Type = "list", Description = "shots you aren't happy with, and why" }],
            },
            new()
            {
                Id = "edit", Name = "Edit", Agent = "claude", Helpers = ["make-shots", "narration"],
                Instructions = "Put the film together as film.mp4: 1920 x 1080, the shots in order on the narration's timing, captions in film.srt, and sound at about -14 LUFS. Watch it through frames at every cut.\n"
                    + "When the film comes back, fix what was named. Ask the step that made a shot or the narration when the piece itself has to change.",
                Good = "Picture and words fit at every cut. There are no gaps, black frames or clipped words.",
                Inputs = [new() { Name = "clips", Type = "list", Description = "the shots in order" }, new() { Name = "narration", Type = "file", Description = "the narration" }],
                Outputs = [new() { Name = "film", Type = "file", Description = "film.mp4" }, new() { Name = "seconds", Type = "number", Description = "its length, measured" }],
            },
            new()
            {
                Id = "check-film", Name = "Check the film", Kind = FlowNode.Gate, Agent = "codex", Fresh = true, Tools = ReadOnly(),
                Instructions = "Check the film itself with ffprobe and ffmpeg: its size, length, sound level, black or frozen stretches, and frames from each shot. Put working files in the system's temporary folder. Compare it with script.md and shots.md.",
                Good = "The film is 1920 x 1080 and as long as the script. Each shot shows what the shot list says while its words are said. All text on screen is spelled right. The sound is between -16 and -12 LUFS. There are no black or frozen stretches that weren't planned.",
                Inputs = [new() { Name = "film", Type = "file", Description = "the film" }],
                Outputs = [new() { Name = "findings", Type = "list", Description = "each problem, with its time in the film. Empty for a pass." }],
            },
            new() { Id = "approve-film", Name = "Approve the film", Kind = FlowNode.User, Instructions = "Watch film.mp4. Approve it, or send it back with what to change. Nothing is published." },
        ],
        [
            new() { From = "research", To = "script" },
            new() { From = "script", To = "check-script" },
            new() { From = "check-script", To = "script", When = FlowLink.Fail, MaxPasses = 3 },
            new() { From = "check-script", To = "approve-script", When = FlowLink.Pass },
            new() { From = "approve-script", To = "script", When = FlowLink.Fail, MaxPasses = 5 },
            new() { From = "approve-script", To = "shot-list", When = FlowLink.Pass },
            new() { From = "shot-list", To = "approve-cost" },
            new() { From = "approve-cost", To = "shot-list", When = FlowLink.Fail, MaxPasses = 5 },
            new() { From = "approve-cost", To = "narration", When = FlowLink.Pass },
            new() { From = "approve-cost", To = "make-shots", When = FlowLink.Pass },
            new() { From = "narration", To = "make-shots" },
            new() { From = "narration", To = "edit" },
            new() { From = "make-shots", To = "edit" },
            new() { From = "edit", To = "check-film" },
            new() { From = "check-film", To = "edit", When = FlowLink.Fail, MaxPasses = 3 },
            new() { From = "check-film", To = "approve-film", When = FlowLink.Pass },
            new() { From = "approve-film", To = "edit", When = FlowLink.Fail, MaxPasses = 5 },
        ],
        [
            new()
            {
                Id = "credits", Name = "Credits spent", Unit = "credits", Steps = ["narration", "make-shots", "edit"], Required = true, Limit = 100, Show = "steps",
                Instructions = "Before you make anything that costs credits, check that it fits under the limit. Right after it, add what the service says it cost, with what it was for as the note.",
            },
            new()
            {
                Id = "shots-done", Name = "Shots done", Steps = ["shot-list", "make-shots"], Combine = FlowGadget.Latest, AtLimit = FlowGadget.Goal,
                Instructions = "The shot list sets the goal to the number of shots and the value to 0. The step that makes them sets the value after each one.",
            },
            new() { Id = "tokens", Name = "Tokens used", Source = FlowGadget.Tokens, Show = "steps" },
        ]);

    private static FlowTemplate Blank() => Of("Blank", "One step to start from.",
        [new() { Id = "step-1", Name = "Step 1", Instructions = "Do the task." }], []);
}
