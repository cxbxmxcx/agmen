using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Plugins;

/// <summary>A skill a plugin hands out: a SKILL.md with a name and a description, and any files beside it.</summary>
public sealed record PluginSkill(string Name, string Description, string Folder)
{
    public string File => Path.Combine(Folder, "SKILL.md");
    /// <summary>The plugin's folder: skills live in its skills folder.</summary>
    public string Root => Path.GetDirectoryName(Path.GetDirectoryName(Folder.TrimEnd('\\')))!;
}

/// <summary>A part a session plays in the plugin's workflow: what it is told, and which skills it gets.</summary>
public sealed record PluginRole(string Id, string Name, string Icon, string Instructions,
                                IReadOnlyList<string> Skills, IReadOnlyList<AgentKind> Agents)
{
    public string Label => $"{Icon} {Name}".Trim();
}

/// <summary>
/// One step of the workflow. A stage with a role is that role's work; one without is the
/// primary's. An approval stage is the user's own: it waits for them, and one that chooses also
/// asks which session's result to take. A stage with a gate is work that ends with the user's
/// approval: the gate says what they approve, and the workflow can't move past it until they do.
/// </summary>
public sealed record PluginStage(string Id, string Name, string Description, string? Role, bool Approval, bool Choose, string Gate = "")
{
    /// <summary>Whether the workflow needs the user's approval before it moves past this stage.</summary>
    public bool WaitsForUser => Approval || Gate.Length > 0;
}

public sealed class PluginError(string message) : Exception(message);

/// <summary>
/// A workspace plugin: a folder with an agmen-plugin.json that gives a workspace roles, skills
/// and a workflow. Agmen hands each session its role's skills through its own tools, so the
/// same plugin works with every agent and changes none of their own settings.
/// </summary>
public sealed class WorkspacePlugin
{
    public const string ManifestName = "agmen-plugin.json";
    private static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9-]{0,47}$", RegexOptions.Compiled);
    private const int MaxText = 64 * 1024;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public string Icon { get; init; } = "";
    public required string Folder { get; init; }
    /// <summary>What the primary follows: the plugin's procedure for running the workflow.</summary>
    public string PrimaryInstructions { get; init; } = "";
    public IReadOnlyList<string> PrimarySkills { get; init; } = [];
    public IReadOnlyList<PluginRole> Roles { get; init; } = [];
    public IReadOnlyDictionary<string, PluginSkill> Skills { get; init; } = new Dictionary<string, PluginSkill>();
    public IReadOnlyList<PluginStage> Stages { get; init; } = [];
    public IReadOnlySet<string> Capabilities { get; init; } = new HashSet<string>();

    public string Label => $"{Icon} {Name}".Trim();

    public PluginRole? Role(string? id) => id is null ? null : Roles.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public PluginStage? Stage(string? id) => id is null ? null : Stages.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public int StageIndex(string? id) => Stage(id) is { } stage ? Stages.ToList().IndexOf(stage) : -1;

    /// <summary>The skills a session gets: its role's, or the primary's when it has no role.</summary>
    public IReadOnlyList<PluginSkill> SkillsFor(PluginRole? role, bool primary) =>
        (role?.Skills ?? (primary ? PrimarySkills : [])).Select(n => Skills[n]).ToList();

    // ------------------------------------------------------------ loading

    private sealed class Manifest
    {
        public int Schema { get; set; }
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public string? Icon { get; set; }
        public PrimaryPart? Primary { get; set; }
        public List<string>? Capabilities { get; set; }
        public List<RolePart>? Roles { get; set; }
        public WorkflowPart? Workflow { get; set; }
    }
    private sealed class PrimaryPart { public string? Instructions { get; set; } public List<string>? Skills { get; set; } }
    private sealed class RolePart
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Icon { get; set; }
        public string? Instructions { get; set; }
        public List<string>? Skills { get; set; }
        public List<string>? Agents { get; set; }
    }
    private sealed class WorkflowPart { public List<StagePart>? Stages { get; set; } }
    private sealed class StagePart
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Role { get; set; }
        public bool Approval { get; set; }
        public bool Choose { get; set; }
        public string? Gate { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Read and check a plugin folder. Anything wrong with it throws a <see cref="PluginError"/> that says what.</summary>
    public static WorkspacePlugin Load(string folder)
    {
        folder = Path.GetFullPath(folder);
        var path = Path.Combine(folder, ManifestName);
        if (!File.Exists(path)) throw new PluginError($"{folder} has no {ManifestName}.");
        Manifest m;
        try { m = JsonSerializer.Deserialize<Manifest>(ReadText(path), Options) ?? throw new PluginError($"{ManifestName} is empty."); }
        catch (JsonException e) { throw new PluginError($"{ManifestName} isn't valid JSON: {e.Message}"); }
        if (m.Schema != 1) throw new PluginError($"{ManifestName} needs \"schema\": 1.");
        if (m.Id is null || !IdPattern.IsMatch(m.Id)) throw new PluginError("The plugin id must be lowercase letters, digits and dashes.");
        if (string.IsNullOrWhiteSpace(m.Name)) throw new PluginError("The plugin needs a name.");

        // Every skill folder, whether a role uses it or not, so a missing reference is caught below.
        var skills = new Dictionary<string, PluginSkill>(StringComparer.OrdinalIgnoreCase);
        var skillsDir = Path.Combine(folder, "skills");
        if (Directory.Exists(skillsDir))
            foreach (var dir in Directory.EnumerateDirectories(skillsDir).Order(StringComparer.OrdinalIgnoreCase))
            {
                var skill = ReadSkill(dir);
                skills[skill.Name] = skill;
            }

        IReadOnlyList<string> SkillList(List<string>? names, string owner)
        {
            var list = names ?? [];
            foreach (var n in list)
                if (!skills.ContainsKey(n)) throw new PluginError($"{owner} uses the skill '{n}', but skills\\{n}\\SKILL.md doesn't exist.");
            return list.Select(n => skills[n].Name).Distinct().ToList();
        }

        var roles = new List<PluginRole>();
        foreach (var r in m.Roles ?? [])
        {
            if (r.Id is null || !IdPattern.IsMatch(r.Id)) throw new PluginError("Each role needs an id of lowercase letters, digits and dashes.");
            if (r.Id == "primary") throw new PluginError("'primary' is the primary session, not a role.");
            if (roles.Any(x => x.Id == r.Id)) throw new PluginError($"Two roles are called '{r.Id}'.");
            var agents = new List<AgentKind>();
            // A plugin written for an earlier version may name an agent Agmen no longer runs.
            foreach (var a in (r.Agents ?? []).Where(a => AgentProfiles.Retired(a) is null))
                agents.Add(AgentProfiles.Parse(a) ?? throw new PluginError($"Role '{r.Id}' names an unknown agent '{a}'."));
            roles.Add(new PluginRole(r.Id, string.IsNullOrWhiteSpace(r.Name) ? r.Id : r.Name.Trim(), r.Icon?.Trim() ?? "",
                InstructionsFrom(folder, r.Instructions, $"Role '{r.Id}'"), SkillList(r.Skills, $"Role '{r.Id}'"), agents));
        }

        var stages = new List<PluginStage>();
        foreach (var s in m.Workflow?.Stages ?? [])
        {
            if (s.Id is null || !IdPattern.IsMatch(s.Id)) throw new PluginError("Each stage needs an id of lowercase letters, digits and dashes.");
            if (stages.Any(x => x.Id == s.Id)) throw new PluginError($"Two stages are called '{s.Id}'.");
            if (s.Role is not null && roles.All(r => r.Id != s.Role)) throw new PluginError($"Stage '{s.Id}' is for the role '{s.Role}', which the plugin doesn't define.");
            if (s.Choose && !s.Approval) throw new PluginError($"Stage '{s.Id}' chooses a result, so it must be an approval stage.");
            stages.Add(new PluginStage(s.Id, string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name.Trim(), s.Description?.Trim() ?? "", s.Role, s.Approval, s.Choose, s.Gate?.Trim() ?? ""));
        }
        if (stages.Count == 0) throw new PluginError("The plugin's workflow needs at least one stage.");

        return new WorkspacePlugin
        {
            Id = m.Id,
            Name = m.Name.Trim(),
            Version = m.Version?.Trim() ?? "",
            Description = m.Description?.Trim() ?? "",
            Icon = m.Icon?.Trim() ?? "",
            Folder = folder,
            PrimaryInstructions = InstructionsFrom(folder, m.Primary?.Instructions, "The primary"),
            PrimarySkills = SkillList(m.Primary?.Skills, "The primary"),
            Roles = roles,
            Skills = skills,
            Stages = stages,
            Capabilities = (m.Capabilities ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>A skill folder: its SKILL.md starts with a front matter block that names it and says when to use it.</summary>
    internal static PluginSkill ReadSkill(string dir)
    {
        var file = Path.Combine(dir, "SKILL.md");
        var folderName = Path.GetFileName(dir);
        if (!File.Exists(file)) throw new PluginError($"skills\\{folderName} has no SKILL.md.");
        var (front, _) = SplitFrontMatter(ReadText(file));
        if (front is null) throw new PluginError($"skills\\{folderName}\\SKILL.md must start with a --- front matter block.");
        front.TryGetValue("name", out var name);
        front.TryGetValue("description", out var description);
        if (name != folderName) throw new PluginError($"skills\\{folderName}\\SKILL.md must give name: {folderName}.");
        if (string.IsNullOrWhiteSpace(description)) throw new PluginError($"skills\\{folderName}\\SKILL.md needs a description.");
        return new PluginSkill(name, description, dir);
    }

    /// <summary>The key: value lines between the opening and closing ---, and the text after them.</summary>
    internal static (Dictionary<string, string>? Front, string Body) SplitFrontMatter(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---") return (null, text);
        var front = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? key = null;
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim() == "---")
            {
                foreach (var k in front.Keys.ToList()) front[k] = front[k].Trim().Trim('"');
                return (front, string.Join("\n", lines.Skip(i + 1)).TrimStart('\n'));
            }
            // An indented line goes on with the key before it, as in YAML's "description: >" blocks.
            if (key is not null && line.Length > 0 && char.IsWhiteSpace(line[0]))
            {
                front[key] = (front[key] + " " + line.Trim()).Trim();
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) { key = null; continue; }
            key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            front[key] = value is ">" or "|" or ">-" or "|-" or ">+" or "|+" ? "" : value;
        }
        return (null, text);
    }

    /// <summary>
    /// An instructions file's text, without a front matter block (so a Claude Code agent file
    /// serves as a role's instructions), with the plugin's folder put in for its placeholders.
    /// </summary>
    private static string InstructionsFrom(string folder, string? file, string owner)
    {
        if (string.IsNullOrWhiteSpace(file)) return "";
        var path = Inside(folder, file) ?? throw new PluginError($"{owner}'s instructions must be a file inside the plugin folder.");
        if (!File.Exists(path)) throw new PluginError($"{owner}'s instructions file {file} doesn't exist.");
        var text = ReadText(path);
        var (front, body) = SplitFrontMatter(text);
        return Expand(front is null ? text : body, folder).Trim();
    }

    /// <summary>
    /// Put real folders in for the placeholders a plugin's text may use: ${AGMEN_PLUGIN_ROOT} and
    /// ${CLAUDE_PLUGIN_ROOT} for the plugin's folder, and ${AGMEN_SKILL_DIR} and ${CLAUDE_SKILL_DIR}
    /// for the skill's. A plugin written for Claude Code then works with every agent.
    /// </summary>
    public static string Expand(string text, string root, string? skillDir = null)
    {
        root = root.TrimEnd('\\');
        text = text.Replace("${AGMEN_PLUGIN_ROOT}", root).Replace("${CLAUDE_PLUGIN_ROOT}", root);
        if (skillDir is null) return text;
        skillDir = skillDir.TrimEnd('\\');
        return text.Replace("${AGMEN_SKILL_DIR}", skillDir).Replace("${CLAUDE_SKILL_DIR}", skillDir);
    }

    /// <summary>A path inside the folder, or null for one that leads out of it.</summary>
    internal static string? Inside(string folder, string relative)
    {
        if (Path.IsPathRooted(relative)) return null;
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    internal static string ReadText(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxText) throw new PluginError($"{info.Name} is larger than {MaxText / 1024} KB.");
        return File.ReadAllText(path);
    }

    // ------------------------------------------------------------ skills for sessions

    /// <summary>
    /// A skill's text for read_skill: its SKILL.md without the front matter, or one of the files
    /// in its folder, with a list of the others.
    /// </summary>
    public static string ReadSkillText(PluginSkill skill, string? file)
    {
        if (!string.IsNullOrWhiteSpace(file) && !file.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
        {
            var path = Inside(skill.Folder, file) ?? throw new PluginError("Name a file inside the skill's folder.");
            if (!File.Exists(path)) throw new PluginError($"The skill {skill.Name} has no file {file}.");
            var relative = Path.GetRelativePath(skill.Folder, path);
            // Pictures, spreadsheets and large files are opened from disk, not passed through Agmen.
            if (new FileInfo(path).Length > MaxText || !IsText(path))
                return $"# {skill.Name}: {relative}\n\nThis file isn't text Agmen passes on. Open it at {path}";
            return $"# {skill.Name}: {relative}\n\n{Expand(ReadText(path), skill.Root, skill.Folder)}";
        }
        var (_, body) = SplitFrontMatter(ReadText(skill.File));
        var others = Directory.EnumerateFiles(skill.Folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(skill.Folder, p))
            .Where(p => !p.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        return $"# Skill: {skill.Name}\n\nThis skill's folder is {skill.Folder}, in the plugin folder {skill.Root}. "
               + "Relative paths in it start from the skill's folder unless it says otherwise.\n\n"
               + Expand(body.Trim(), skill.Root, skill.Folder)
               + (others.Count == 0 ? "" : $"\n\nFiles in this skill (read one with read_skill and file, or open it in the folder above): {string.Join(", ", others)}");
    }

    /// <summary>Whether a file reads as text: no NUL byte in its first 8 KB.</summary>
    private static bool IsText(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[8192];
        int read = stream.Read(buffer, 0, buffer.Length);
        return Array.IndexOf(buffer, (byte)0, 0, read) < 0;
    }
}

/// <summary>
/// The plugins a workspace can run: those that come with Agmen, and those added to this
/// workspace alone, which replace a built-in one with the same id. A plugin is added either in
/// place (a folder elsewhere, listed in the workspace's plugins.json: right for a plugin you are
/// writing) or as a copy in the workspace's own plugins folder (a plugin installed from a .zip).
/// Other workspaces see neither.
/// </summary>
public static class PluginCatalog
{
    public static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "plugins");
    /// <summary>This workspace's own plugin copies.</summary>
    public static string WorkspaceFolder => Path.Combine(AppPaths.DataDir, "plugins");
    /// <summary>The folders this workspace uses in place.</summary>
    public static string ListFile => Path.Combine(AppPaths.DataDir, "plugins.json");

    public enum Source { BuiltIn, Copy, InPlace }

    public sealed record Entry(string Folder, WorkspacePlugin? Plugin, string? Error, Source From)
    {
        public string Id => Plugin?.Id ?? Path.GetFileName(Folder.TrimEnd('\\'));
        public bool Removable => From != Source.BuiltIn;
    }

    /// <summary>Every plugin this workspace can run, loaded, or with the reason it can't be.</summary>
    public static List<Entry> All()
    {
        var found = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        void Add(string dir, Source from)
        {
            if (!File.Exists(Path.Combine(dir, WorkspacePlugin.ManifestName)))
            {
                if (from == Source.InPlace) found[Path.GetFileName(dir.TrimEnd('\\'))] = new Entry(dir, null, $"{dir} has no {WorkspacePlugin.ManifestName}.", from);
                return;
            }
            try
            {
                var plugin = WorkspacePlugin.Load(dir);
                found[plugin.Id] = new Entry(dir, plugin, null, from);
            }
            catch (Exception e) when (e is PluginError or IOException or UnauthorizedAccessException)
            {
                found[Path.GetFileName(dir.TrimEnd('\\'))] = new Entry(dir, null, e.Message, from);
            }
        }
        foreach (var dir in Folders(BuiltInFolder)) Add(dir, Source.BuiltIn);
        foreach (var dir in Folders(WorkspaceFolder)) Add(dir, Source.Copy);
        foreach (var dir in InPlace()) Add(dir, Source.InPlace);
        return found.Values.OrderBy(v => v.Plugin?.Name ?? v.Folder, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> Folders(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase)
            : [];

    public static WorkspacePlugin? Find(string? id) =>
        id is null ? null : All().FirstOrDefault(p => p.Plugin?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true)?.Plugin;

    /// <summary>The folders listed in plugins.json.</summary>
    internal static List<string> InPlace() =>
        SafeFile.Load<List<string>>(ListFile)?.Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? [];

    private static void SaveInPlace(List<string> folders) => SafeFile.Save(ListFile, folders, backup: true);

    private static bool SameFolder(string a, string b) =>
        Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Use a plugin folder where it is. It must load, and its id must be new to this workspace or already belong to that folder.</summary>
    public static WorkspacePlugin AddInPlace(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        var plugin = WorkspacePlugin.Load(folder);
        if (All().FirstOrDefault(e => e.Plugin?.Id == plugin.Id && e.From != Source.BuiltIn) is { } same && !SameFolder(same.Folder, folder))
            throw new PluginError($"This workspace already has a plugin '{plugin.Id}', from {same.Folder}. Remove it first.");
        var list = InPlace();
        if (!list.Any(f => SameFolder(f, folder))) list.Add(folder);
        SaveInPlace(list);
        Log.Write($"plugin: this workspace now uses {plugin.Name} {plugin.Version} from {folder}");
        return plugin;
    }

    /// <summary>The most a plugin's .zip may unpack to.</summary>
    internal const long MaxZipBytes = 200L << 20;
    internal const int MaxZipFiles = 5_000;

    /// <summary>
    /// Install a copy of a plugin from a .zip into this workspace's plugins folder. The zip holds
    /// agmen-plugin.json at its top, or inside its one top folder. A copy with the same id is replaced.
    /// </summary>
    public static WorkspacePlugin InstallZip(string zip)
    {
        var staging = Path.Combine(WorkspaceFolder, ".staging-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(staging);
            try
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
                if (archive.Entries.Count > MaxZipFiles || archive.Entries.Sum(e => e.Length) > MaxZipBytes)
                    throw new PluginError($"{Path.GetFileName(zip)} unpacks to more than {MaxZipBytes >> 20} MB or {MaxZipFiles:N0} files, far more than a plugin's instructions and skills take, so Agmen didn't install it.");
                System.IO.Compression.ZipFileExtensions.ExtractToDirectory(archive, staging);
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { throw new PluginError($"Agmen couldn't open {Path.GetFileName(zip)}: {e.Message}"); }
            var root = staging;
            if (!File.Exists(Path.Combine(root, WorkspacePlugin.ManifestName))
                && Directory.GetDirectories(root) is [var only] && Directory.GetFiles(root).Length == 0)
                root = only;
            var plugin = WorkspacePlugin.Load(root);
            if (All().FirstOrDefault(e => e.Plugin?.Id == plugin.Id && e.From == Source.InPlace) is { } inPlace)
                throw new PluginError($"This workspace uses '{plugin.Id}' from {inPlace.Folder}. Remove it first.");
            var target = Path.Combine(WorkspaceFolder, plugin.Id);
            if (Directory.Exists(target)) Recycle(target);
            Directory.Move(root, target);
            Log.Write($"plugin: installed {plugin.Name} {plugin.Version} in this workspace, from {zip}");
            return WorkspacePlugin.Load(target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    /// <summary>Take a plugin out of this workspace. A folder used in place stays where it is; a copy goes to the Recycle Bin.</summary>
    public static void Remove(Entry entry)
    {
        switch (entry.From)
        {
            case Source.InPlace:
                SaveInPlace(InPlace().Where(f => !SameFolder(f, entry.Folder)).ToList());
                break;
            case Source.Copy:
                Recycle(entry.Folder);
                break;
            default:
                throw new PluginError($"{entry.Id} comes with Agmen and can't be removed.");
        }
        Log.Write($"plugin: removed {entry.Id} from this workspace");
    }

    private static void Recycle(string folder) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
}
