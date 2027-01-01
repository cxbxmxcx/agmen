using System.IO;
using Agmen.Agents;
using Agmen.Mcp;
using Agmen.Plugins;

namespace Agmen.Tests;

/// <summary>
/// Workspace plugins: the bundled bake-off loads, a broken plugin says what's wrong with it, the
/// workflow holds at approval stages, the tools appear only in a plugin workspace, skills stay in
/// their folders, and worktrees keep parallel sessions apart.
/// </summary>
internal static class PluginChecks
{
    internal static void Run()
    {
        BundledBakeoff();
        BrokenPlugins();
        WorkflowRules();
        Tools();
        Skills();
        GatedStages();
        ClaudeStylePlugin();
        WorkspaceCatalog();
        WorktreeChecks();
    }

    /// <summary>A stage with a gate is the primary's work, and the run can't pass it until the user approves.</summary>
    private static void GatedStages()
    {
        var root = Temp();
        try
        {
            File.WriteAllText(Path.Combine(root, WorkspacePlugin.ManifestName), """
                { "schema": 1, "id": "film", "name": "Film",
                  "workflow": { "stages": [ { "id": "story", "gate": "The director approves the script." }, { "id": "shoot" } ] } }
                """);
            var plugin = WorkspacePlugin.Load(root);
            var story = plugin.Stage("story")!;
            Check(story is { Approval: false, WaitsForUser: true, Gate: "The director approves the script." } && !plugin.Stage("shoot")!.WaitsForUser,
                "a gate makes a working stage wait for the user");
            var now = DateTimeOffset.Now;
            var run = Workflow.Start(plugin, "Short film", now);
            try { Workflow.Advance(plugin, run, "shoot"); throw new Exception("Plugin check failed: the run went past a gate the user hadn't approved."); }
            catch (PluginError e) when (e.Message.Contains("approval")) { }
            Check(Workflow.Describe(plugin, run, _ => true).Contains("gate: The director approves the script.") && Workflow.Describe(plugin, run, _ => true).Contains("needs the user's approval"),
                "workflow_status shows the gate");
            var primary = new WorkflowLane { Name = "Primary", Role = "primary" };
            run.Lanes.Add(primary);
            Check(!Workflow.AwaitsUser(plugin, run, _ => true), "a gated stage doesn't wait on the user while its work goes on");
            Workflow.Report(plugin, run, primary, "story", "done", null, now);
            Check(Workflow.AwaitsUser(plugin, run, _ => true), "a gated stage waits on the user once its work is done");
            Workflow.Approve(plugin, run, "story", null, now);
            Check(!Workflow.AwaitsUser(plugin, run, _ => true), "an approved gate no longer waits on the user");
            Workflow.Advance(plugin, run, "shoot");
            Check(run.Stage == "shoot", "after the user approves the gate the run moves on");
        }
        finally { DeleteTree(root); }
    }

    /// <summary>
    /// A plugin written for Claude Code: agent files as role instructions (front matter dropped),
    /// ${CLAUDE_PLUGIN_ROOT} filled in, and a description written across several lines.
    /// </summary>
    private static void ClaudeStylePlugin()
    {
        var root = Temp();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "agents"));
            File.WriteAllText(Path.Combine(root, "agents", "critic.md"),
                "---\nname: critic\ndescription: Reviews things.\ntools: [Read, Grep]\n---\n\nRead `${CLAUDE_PLUGIN_ROOT}/docs/rules.md` first.\n");
            WriteSkill(root, "review", "---\nname: review\ndescription: >\n  Review a draft\n  against the rules.\n---\n\nRun `${CLAUDE_PLUGIN_ROOT}/scripts/check.py`, then read ${CLAUDE_SKILL_DIR}/notes.md.");
            File.WriteAllText(Path.Combine(root, "skills", "review", "notes.md"), "See ${AGMEN_PLUGIN_ROOT}/docs.");
            File.WriteAllBytes(Path.Combine(root, "skills", "review", "frame.png"), [0x89, 0x50, 0x4E, 0x47, 0, 0, 1, 2]);
            File.WriteAllText(Path.Combine(root, WorkspacePlugin.ManifestName), """
                { "schema": 1, "id": "crit", "name": "Crit",
                  "roles": [ { "id": "critic", "instructions": "agents/critic.md", "skills": ["review"] } ],
                  "workflow": { "stages": [ { "id": "go", "role": "critic" } ] } }
                """);
            var plugin = WorkspacePlugin.Load(root);
            var critic = plugin.Role("critic")!;
            Check(!critic.Instructions.Contains("tools:") && critic.Instructions.StartsWith("Read `") && critic.Instructions.Contains(root + "/docs/rules.md"),
                "an agent file serves as a role's instructions, with the plugin's folder filled in");
            var skill = plugin.Skills["review"];
            Check(skill.Description == "Review a draft against the rules." && skill.Root == root.TrimEnd('\\'), "a folded description reads as one line, and the skill knows its plugin");
            var text = WorkspacePlugin.ReadSkillText(skill, null);
            Check(text.Contains(root + "/scripts/check.py") && text.Contains(skill.Folder + "/notes.md") && text.Contains($"This skill's folder is {skill.Folder}")
                  && !text.Contains("${"), "a skill's text has its folders filled in");
            Check(WorkspacePlugin.ReadSkillText(skill, "notes.md").Contains(root + "/docs"), "a skill's other files have the plugin's folder filled in");
            Check(WorkspacePlugin.ReadSkillText(skill, "frame.png").Contains("Open it at " + Path.Combine(skill.Folder, "frame.png")),
                "a picture in a skill is pointed to, not passed through");
            Check(PluginCheck.Describe(plugin).Contains("critic") && PluginCheck.Describe(plugin).Contains("loads."), "--check-plugin describes the plugin");
        }
        finally { DeleteTree(root); }
    }

    /// <summary>A plugin added to one workspace, in place or from a .zip, and removed again.</summary>
    private static void WorkspaceCatalog()
    {
        var source = Temp();
        var zipDir = Temp();
        try
        {
            File.Delete(PluginCatalog.ListFile);
            if (Directory.Exists(PluginCatalog.WorkspaceFolder)) Directory.Delete(PluginCatalog.WorkspaceFolder, true);
            void Manifest(string dir, string id, string version) =>
                File.WriteAllText(Path.Combine(dir, WorkspacePlugin.ManifestName),
                    $$"""{ "schema": 1, "id": "{{id}}", "name": "{{id}}", "version": "{{version}}", "workflow": { "stages": [ { "id": "go" } ] } }""");
            Manifest(source, "mine", "1.0");
            Check(PluginCatalog.All().All(e => e.From == PluginCatalog.Source.BuiltIn), "a new workspace has only Agmen's own plugins");

            var added = PluginCatalog.AddInPlace(source);
            var entry = PluginCatalog.All().Single(e => e.Id == "mine");
            Check(added.Id == "mine" && entry.From == PluginCatalog.Source.InPlace && entry.Removable && PluginCatalog.Find("mine")?.Version == "1.0",
                "a plugin folder is used in place by this workspace");
            PluginCatalog.AddInPlace(source + "\\");
            Check(PluginCatalog.InPlace().Count == 1, "adding the same folder twice lists it once");

            // The same id from a zip clashes with the one used in place.
            var packed = Path.Combine(zipDir, "inner");
            Directory.CreateDirectory(packed);
            Manifest(packed, "mine", "2.0");
            var zip = Path.Combine(Path.GetTempPath(), $"agmen-plugin-{Guid.NewGuid():N}.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(zipDir, zip);
            try
            {
                try { PluginCatalog.InstallZip(zip); throw new Exception("Plugin check failed: a zip replaced a plugin used in place."); }
                catch (PluginError e) when (e.Message.Contains("Remove it first")) { }

                PluginCatalog.Remove(entry);
                Check(PluginCatalog.Find("mine") is null && File.Exists(Path.Combine(source, WorkspacePlugin.ManifestName)),
                    "removing a plugin used in place leaves its folder alone");

                var huge = zip + "-huge.zip";
                try
                {
                    using (var archive = System.IO.Compression.ZipFile.Open(huge, System.IO.Compression.ZipArchiveMode.Create))
                        for (int i = 0; i <= PluginCatalog.MaxZipFiles; i++) archive.CreateEntry($"f{i}");
                    PluginCatalog.InstallZip(huge);
                    throw new Exception("Plugin check failed: a zip with too many files was installed.");
                }
                catch (PluginError e) when (e.Message.Contains("more than 200 MB")) { }
                finally { File.Delete(huge); }

                var installed = PluginCatalog.InstallZip(zip);
                var copy = PluginCatalog.All().Single(e => e.Id == "mine");
                Check(installed.Version == "2.0" && copy.From == PluginCatalog.Source.Copy && copy.Folder == Path.Combine(PluginCatalog.WorkspaceFolder, "mine")
                      && !Directory.EnumerateDirectories(PluginCatalog.WorkspaceFolder, ".staging-*").Any(),
                    "a plugin from a .zip with one top folder is installed as a copy in this workspace");
                try { PluginCatalog.Remove(PluginCatalog.All().First(e => e.From == PluginCatalog.Source.BuiltIn)); throw new Exception("Plugin check failed: a built-in plugin was removed."); }
                catch (PluginError) { }
            }
            finally { File.Delete(zip); }

            File.WriteAllText(PluginCatalog.ListFile, "[ \"C:\\\\no\\\\such\\\\plugin\" ]");
            Check(PluginCatalog.All().Any(e => e.Plugin is null && e.Error!.Contains("has no")), "a listed folder that's gone shows as one that can't load");
        }
        finally
        {
            File.Delete(PluginCatalog.ListFile);
            if (Directory.Exists(PluginCatalog.WorkspaceFolder)) Directory.Delete(PluginCatalog.WorkspaceFolder, true);
            DeleteTree(source);
            DeleteTree(zipDir);
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "src", "Agmen.csproj"))) return dir.FullName;
        throw new Exception("Plugin check: can't find the repository from the test's folder.");
    }

    private static WorkspacePlugin Bakeoff() => WorkspacePlugin.Load(Path.Combine(RepoRoot(), "src", "BuiltInPlugins", "software-bakeoff"));

    private static void BundledBakeoff()
    {
        var plugin = Bakeoff();
        Check(plugin.Id == "software-bakeoff" && plugin.Capabilities.Contains("worktrees"), "the bake-off loads with its worktree capability");
        var implementer = plugin.Role("implementer") ?? throw new Exception("Plugin check failed: the bake-off has no implementer.");
        Check(implementer.Agents.SequenceEqual([AgentKind.Claude, AgentKind.Codex, AgentKind.Antigravity]), "the implementer suits Claude, Codex and Antigravity");
        Check(implementer.Instructions.Contains("bakeoff-rules") && implementer.Skills.Count == 4, "the implementer has its instructions and four skills");
        Check(plugin.PrimaryInstructions.Contains("create_worktree") && plugin.PrimarySkills.SequenceEqual(["write-brief", "scorecard"]), "the primary has its procedure and skills");
        Check(plugin.Stages.Select(s => s.Id).SequenceEqual(["scope", "implement", "review", "compare", "pick", "land"]), "the bake-off's stages are in order");
        Check(plugin.Stage("pick") is { Approval: true, Choose: true }, "the user picks the result");

        var section = Orchestration.PrimarySetup.PluginSection(plugin);
        Check(section.Contains("## Workspace plugin: Software bake-off") && section.Contains("`create_worktree`") && section.Contains("### The plugin's procedure"),
            "the primary's instructions carry the plugin");
        Check(Orchestration.PrimarySetup.PluginSection(null) == "", "a workspace without a plugin adds nothing to the primary's instructions");
    }

    private static void BrokenPlugins()
    {
        var root = Temp();
        try
        {
            void Expect(string what, string manifest, string fragment, Action<string>? setup = null)
            {
                var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, WorkspacePlugin.ManifestName), manifest);
                setup?.Invoke(dir);
                try
                {
                    WorkspacePlugin.Load(dir);
                    throw new Exception($"Plugin check failed: {what} loaded.");
                }
                catch (PluginError e) when (e.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase)) { }
                catch (PluginError e) { throw new Exception($"Plugin check failed: {what} said '{e.Message}', not '{fragment}'."); }
            }
            const string stages = """ "workflow": { "stages": [ { "id": "go" } ] } """;
            Expect("a manifest that isn't JSON", "{ nope", "valid JSON");
            Expect("a manifest without a schema", $$"""{ "id": "x", "name": "X", {{stages}} }""", "schema");
            Expect("an id with capitals", $$"""{ "schema": 1, "id": "Bad Id", "name": "X", {{stages}} }""", "id");
            Expect("a workflow without stages", """{ "schema": 1, "id": "x", "name": "X" }""", "at least one stage");
            Expect("a role with a missing skill", $$"""{ "schema": 1, "id": "x", "name": "X", "roles": [ { "id": "dev", "skills": ["ghost"] } ], {{stages}} }""", "ghost");
            Expect("a stage for an unknown role", """{ "schema": 1, "id": "x", "name": "X", "workflow": { "stages": [ { "id": "go", "role": "dev" } ] } }""", "doesn't define");
            Expect("a choice outside an approval", """{ "schema": 1, "id": "x", "name": "X", "workflow": { "stages": [ { "id": "go", "choose": true } ] } }""", "approval stage");
            Expect("a role reading outside the plugin", $$"""{ "schema": 1, "id": "x", "name": "X", "roles": [ { "id": "dev", "instructions": "..\\..\\secret.md" } ], {{stages}} }""", "inside the plugin folder");
            Expect("a role for an unknown agent", $$"""{ "schema": 1, "id": "x", "name": "X", "roles": [ { "id": "dev", "agents": ["gpt"] } ], {{stages}} }""", "unknown agent");
            Expect("a skill whose name doesn't match its folder", $$"""{ "schema": 1, "id": "x", "name": "X", {{stages}} }""", "name: tidy",
                dir => WriteSkill(dir, "tidy", "---\nname: neat\ndescription: d\n---\nbody"));
            Expect("a skill without front matter", $$"""{ "schema": 1, "id": "x", "name": "X", {{stages}} }""", "front matter",
                dir => WriteSkill(dir, "tidy", "# Tidy\nbody"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void WorkflowRules()
    {
        var plugin = Bakeoff();
        var now = DateTimeOffset.Now;
        try { Workflow.Start(plugin, "  ", now); throw new Exception("Plugin check failed: a run started without a title."); }
        catch (PluginError) { }
        var run = Workflow.Start(plugin, "Faster CSV import", now);
        Check(run.Stage == "scope" && run.Plugin == plugin.Id, "a run starts at the first stage");

        Workflow.Advance(plugin, run, "compare");
        Check(run.Stage == "compare", "the primary moves the run freely before an approval");
        Workflow.Advance(plugin, run, "pick");
        Check(run.Stage == "pick", "the run can reach an approval stage");
        try { Workflow.Advance(plugin, run, "land"); throw new Exception("Plugin check failed: the run went past an approval the user hadn't given."); }
        catch (PluginError e) when (e.Message.Contains("approval")) { }

        var claude = Workflow.Lane(run, Guid.NewGuid(), "impl-claude", "claude", "implementer", @"C:\r\.agmen-worktrees\claude");
        var codex = Workflow.Lane(run, Guid.NewGuid(), "impl-codex", "codex", "implementer", @"C:\r\.agmen-worktrees\codex");
        Check(Workflow.Lane(run, claude.TabId, "impl-claude", "claude", "", claude.Folder) == claude && run.Lanes.Count == 2 && claude.Role == "implementer",
            "a session keeps one lane and its role");
        Workflow.Report(plugin, run, claude, "implement", "working", null, now);
        Check(!Workflow.StageFinished(plugin, run, "implement", _ => true), "a stage isn't finished while an implementer works");
        Workflow.Report(plugin, run, claude, "implement", "DONE", "42/42 tests", now);
        Workflow.Report(plugin, run, codex, "implement", "failed", "build broke", now);
        Check(Workflow.StageFinished(plugin, run, "implement", _ => true) && claude.Reports["implement"].State == "done", "a stage finishes once every implementer is done or failed");
        try { Workflow.Report(plugin, run, claude, "implement", "maybe", null, now); throw new Exception("Plugin check failed: an unknown state was taken."); }
        catch (PluginError) { }
        try { Workflow.Report(plugin, run, claude, "deploy", "done", null, now); throw new Exception("Plugin check failed: an unknown stage was taken."); }
        catch (PluginError) { }

        try { Workflow.Approve(plugin, run, "pick", "nobody", now); throw new Exception("Plugin check failed: a choice outside the run was taken."); }
        catch (PluginError) { }
        try { Workflow.Approve(plugin, run, "compare", null, now); throw new Exception("Plugin check failed: a stage without approval was approved."); }
        catch (PluginError) { }
        // The user closed a session: the run goes on without it, and what it had finished still counts.
        var agy = Workflow.Lane(run, Guid.NewGuid(), "impl-antigravity", "antigravity", "implementer", @"C:\r\.agmen-worktrees\antigravity");
        bool AgyClosed(Guid tab) => tab != agy.TabId;
        run.Stage = "implement";
        Check(!Workflow.StageFinished(plugin, run, "implement", _ => true) && Workflow.StageFinished(plugin, run, "implement", AgyClosed), "a stage doesn't wait for a session that was closed");
        Check(!Workflow.StageFinished(plugin, run, "review", _ => false), "a stage nobody worked on isn't finished because they closed");
        Check(Workflow.Describe(plugin, run, _ => true).Contains("impl-antigravity (antigravity): no report yet")
            && Workflow.Describe(plugin, run, AgyClosed).Contains("impl-antigravity (antigravity): its session was closed"), "workflow_status says who is missing at the current stage");
        Check(Workflow.Choices(run, _ => true).Count() == 3 && Workflow.Choices(run, _ => false).Single() == claude, "only a result that exists can be chosen");
        Workflow.Report(plugin, run, agy, "implement", "working", null, now);
        Check(Workflow.StageFinished(plugin, run, "implement", AgyClosed) && Workflow.Describe(plugin, run, AgyClosed).Contains("working (its session was closed)"), "nor for one that had started");
        run.Lanes.Remove(agy);
        run.Stage = "pick";
        Workflow.Approve(plugin, run, "pick", "impl-claude", now);
        // A session that takes the name of one that has closed doesn't take its result with it.
        var second = Workflow.Lane(run, Guid.NewGuid(), "impl-claude", "claude", "implementer", claude.Folder);
        Check(second.Name == "impl-claude" && claude.Name == "impl-claude (earlier)" && run.Approvals["pick"].Choice == claude.Name, "a name belongs to the session that has it now");
        var third = Workflow.Lane(run, Guid.NewGuid(), "impl-claude", "claude", "implementer", claude.Folder);
        Check(second.Name == "impl-claude (earlier 2)" && third.Name == "impl-claude" && run.Lanes.Select(l => l.Name).Distinct().Count() == run.Lanes.Count, "however often it is used again");
        run.Lanes.RemoveAll(l => l == second || l == third);
        claude.Name = "impl-claude";
        run.Approvals["pick"] = run.Approvals["pick"] with { Choice = "impl-claude" };
        Workflow.Advance(plugin, run, "land");
        Check(run.Stage == "land" && run.Approvals["pick"].Choice == "impl-claude", "after the user's choice the run moves on");

        var text = Workflow.Describe(plugin, run, _ => true);
        Check(text.Contains("Faster CSV import") && text.Contains("▶ land") && text.Contains("chose impl-claude") && text.Contains("impl-codex (codex): failed — build broke"),
            "workflow_status shows the run, the choice and each report");
        Check(Workflow.Describe(plugin, null, _ => true).Contains("start_workflow"), "workflow_status says how to start a run");
    }

    private static void Tools()
    {
        var plugin = new McpTools.Features(Plugin: true, Worktrees: true);
        var noWorktrees = new McpTools.Features(Plugin: true, Worktrees: false);
        static HashSet<string> Names(string role, McpTools.Features? f) =>
            McpTools.Catalog(role, f).Select(t => t!["name"]!.GetValue<string>()).ToHashSet();

        Check(!Names("primary", null).Overlaps(McpTools.PluginOnly) && !Names("tab", null).Overlaps(McpTools.PluginOnly),
            "a workspace without a plugin has none of its tools");
        Check(Names("primary", plugin).IsSupersetOf(McpTools.PluginOnly), "the primary of a plugin workspace has every plugin tool");
        var child = Names("tab", plugin);
        Check(child.IsSupersetOf(["list_skills", "read_skill", "workflow_status", "report_stage"]) && !child.Overlaps(["start_workflow", "advance_workflow", "create_worktree"]),
            "a child reports and reads skills, and only the primary runs the workflow");
        Check(!Names("primary", noWorktrees).Contains("create_worktree") && !McpTools.Allowed("primary", "create_worktree", noWorktrees),
            "only a plugin that asks for worktrees gets create_worktree");
        Check(!McpTools.Allowed("tab", "report_stage") && McpTools.Allowed("tab", "report_stage", plugin), "a call is checked against the plugin too");
        var spawn = McpTools.Catalog("primary", plugin).First(t => t!["name"]!.GetValue<string>() == "spawn_child");
        Check(spawn!["inputSchema"]!["properties"]!["role"] is not null, "spawn_child takes a role in a plugin workspace");
        var plain = McpTools.Catalog("primary").First(t => t!["name"]!.GetValue<string>() == "spawn_child");
        Check(plain!["inputSchema"]!["properties"]!["role"] is null, "and not elsewhere");
        Check(McpTools.InstructionsFor("tab", plugin).Contains("report_stage") && !McpTools.InstructionsFor("tab").Contains("report_stage"),
            "a session hears of the plugin only in a plugin workspace");
    }

    private static void Skills()
    {
        var plugin = Bakeoff();
        var rules = plugin.Skills["bakeoff-rules"];
        var text = WorkspacePlugin.ReadSkillText(rules, null);
        Check(text.StartsWith("# Skill: bakeoff-rules") && !text.Contains("description:") && text.Contains("Stay in your worktree"), "read_skill gives the instructions without the front matter");
        Check(plugin.SkillsFor(plugin.Role("implementer"), primary: false).Select(s => s.Name).Contains("review-diff")
              && plugin.SkillsFor(null, primary: true).Count == 2 && plugin.SkillsFor(null, primary: false).Count == 0,
            "each session gets its own role's skills");

        var root = Temp();
        try
        {
            WriteSkill(root, "tidy", "---\nname: tidy\ndescription: Keep it tidy.\n---\n\nUse the checklist.");
            File.WriteAllText(Path.Combine(root, "skills", "tidy", "checklist.md"), "- one");
            File.WriteAllText(Path.Combine(root, "secret.txt"), "no");
            var skill = WorkspacePlugin.ReadSkill(Path.Combine(root, "skills", "tidy"));
            Check(WorkspacePlugin.ReadSkillText(skill, null).Contains("checklist.md"), "a skill lists its other files");
            Check(WorkspacePlugin.ReadSkillText(skill, "checklist.md").Contains("- one"), "read_skill reads a file of the skill");
            foreach (var bad in new[] { @"..\..\secret.txt", Path.Combine(root, "secret.txt") })
            {
                try { WorkspacePlugin.ReadSkillText(skill, bad); throw new Exception($"Plugin check failed: read_skill read {bad}."); }
                catch (PluginError) { }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void WorktreeChecks()
    {
        var root = Temp();
        try
        {
            var repo = Path.Combine(root, "repo");
            Directory.CreateDirectory(repo);
            try { Worktrees.Git(repo, "init", "--quiet", "--initial-branch=main"); }
            catch (PluginError e) when (e.Message.Contains("isn't installed"))
            {
                Console.WriteLine("Plugin checks: git isn't installed, so worktrees weren't checked.");
                return;
            }
            Worktrees.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--quiet", "--allow-empty", "-m", "start");
            File.WriteAllText(Path.Combine(repo, "a.txt"), "one\n");
            Worktrees.Git(repo, "add", "a.txt");
            Worktrees.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--quiet", "-m", "a");
            var head = Worktrees.Git(repo, "rev-parse", "HEAD");

            var made = Worktrees.Create(repo, "codex");
            Check(!made.Reused && made.Branch == "agmen/codex" && made.BaseCommit == head && File.Exists(Path.Combine(made.Folder, "a.txt")),
                "a worktree starts at the repository's commit on its own branch");
            Check(Worktrees.Git(repo, "status", "--porcelain").Length == 0, "the repository doesn't see its worktrees");
            Check(Worktrees.Changes(made.Folder, made.BaseCommit) == "no changes yet", "a fresh worktree has no changes");

            File.AppendAllText(Path.Combine(made.Folder, "a.txt"), "two\nthree\n");
            File.WriteAllText(Path.Combine(made.Folder, "b.txt"), "new\n");
            Check(Worktrees.Changes(made.Folder, made.BaseCommit) == "2 files, +2 −0 (1 new)", "changes count uncommitted and new files");
            try { Worktrees.Create(repo, "codex"); throw new Exception("Plugin check failed: a worktree with uncommitted work was reused."); }
            catch (PluginError e) when (e.Message.Contains("uncommitted")) { }

            Worktrees.Git(made.Folder, "add", "-A");
            Worktrees.Git(made.Folder, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--quiet", "-m", "work");
            var again = Worktrees.Create(repo, "codex");
            Check(again.Reused && again.Folder == made.Folder && again.Branch == "agmen/codex-2" && !File.Exists(Path.Combine(again.Folder, "b.txt")),
                "the next run reuses the folder on a new branch from the start, and the earlier branch stays");
            Check(Worktrees.Git(repo, "rev-parse", "--verify", "--quiet", "refs/heads/agmen/codex").Length > 0, "the earlier run's branch is kept");

            // One that git couldn't finish leaves nothing that looks like earlier work.
            try { Worktrees.Create(repo, "slow", TimeSpan.Zero); throw new Exception("Plugin check failed: git had no time and made a worktree."); }
            catch (PluginError e) when (e.Message.Contains("took more than")) { }
            Check(!Directory.Exists(Path.Combine(repo, Worktrees.FolderName, "slow")) && !Worktrees.Git(repo, "worktree", "list").Contains("slow"), "a stopped worktree is cleared away");
            Check(Worktrees.Create(repo, "slow") is { Reused: false, Branch: "agmen/slow" } slow && File.Exists(Path.Combine(slow.Folder, "a.txt")), "and can be made again");

            try { Worktrees.Create(again.Folder, "nested"); throw new Exception("Plugin check failed: a worktree was made inside a worktree."); }
            catch (PluginError e) when (e.Message.Contains("worktrees")) { }
            try { Worktrees.Create(repo, "../escape"); throw new Exception("Plugin check failed: a worktree name left the folder."); }
            catch (PluginError) { }
            var plain = Path.Combine(root, "plain");
            Directory.CreateDirectory(plain);
            try { Worktrees.Create(plain, "x"); throw new Exception("Plugin check failed: a worktree was made outside a repository."); }
            catch (PluginError) { }
        }
        finally { DeleteTree(root); }
    }

    // ------------------------------------------------------------ helpers

    private static void WriteSkill(string pluginDir, string name, string text)
    {
        var dir = Path.Combine(pluginDir, "skills", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), text);
    }

    private static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agmen-plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Git marks its object files read-only, which Directory.Delete won't remove.</summary>
    private static void DeleteTree(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Plugin check failed: {what}.");
    }
}
