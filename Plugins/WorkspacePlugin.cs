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
}

/// <summary>A part a session plays in the plugin's workflow: what it is told, and which skills it gets.</summary>
public sealed record PluginRole(string Id, string Name, string Icon, string Instructions,
                                IReadOnlyList<string> Skills, IReadOnlyList<AgentKind> Agents)
{
    public string Label => $"{Icon} {Name}".Trim();
}

/// <summary>
/// One step of the workflow. A stage with a role is that role's work; one without is the
/// primary's. An approval stage waits for the user; one that chooses also asks which session's
/// result to take.
/// </summary>
public sealed record PluginStage(string Id, string Name, string Description, string? Role, bool Approval, bool Choose);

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
            foreach (var a in r.Agents ?? [])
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
            stages.Add(new PluginStage(s.Id, string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name.Trim(), s.Description?.Trim() ?? "", s.Role, s.Approval, s.Choose));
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
        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() == "---") return (front, string.Join("\n", lines.Skip(i + 1)).TrimStart('\n'));
            int colon = lines[i].IndexOf(':');
            if (colon > 0) front[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim().Trim('"');
        }
        return (null, text);
    }

    private static string InstructionsFrom(string folder, string? file, string owner)
    {
        if (string.IsNullOrWhiteSpace(file)) return "";
        var path = Inside(folder, file) ?? throw new PluginError($"{owner}'s instructions must be a file inside the plugin folder.");
        if (!File.Exists(path)) throw new PluginError($"{owner}'s instructions file {file} doesn't exist.");
        return ReadText(path).Trim();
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
            return $"# {skill.Name}: {Path.GetRelativePath(skill.Folder, path)}\n\n{ReadText(path)}";
        }
        var (_, body) = SplitFrontMatter(ReadText(skill.File));
        var others = Directory.EnumerateFiles(skill.Folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(skill.Folder, p))
            .Where(p => !p.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        return $"# Skill: {skill.Name}\n\n{body.Trim()}"
               + (others.Count == 0 ? "" : $"\n\nFiles in this skill (read one with read_skill and file): {string.Join(", ", others)}");
    }
}

/// <summary>
/// The plugins Agmen can find: those that come with Agmen, and the user's own, which replace a
/// built-in one with the same id.
/// </summary>
public static class PluginCatalog
{
    public static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "plugins");
    public static string UserFolder => Path.Combine(AppPaths.FamilyDir, "plugins");

    /// <summary>Every plugin folder found, loaded, or with the reason it can't be.</summary>
    public static List<(string Folder, WorkspacePlugin? Plugin, string? Error)> All()
    {
        var found = new Dictionary<string, (string, WorkspacePlugin?, string?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { BuiltInFolder, UserFolder })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (!File.Exists(Path.Combine(dir, WorkspacePlugin.ManifestName))) continue;
                try
                {
                    var plugin = WorkspacePlugin.Load(dir);
                    found[plugin.Id] = (dir, plugin, null);
                }
                catch (Exception e) when (e is PluginError or IOException or UnauthorizedAccessException)
                {
                    found[Path.GetFileName(dir)] = (dir, null, e.Message);
                }
            }
        }
        return found.Values.OrderBy(v => v.Item2?.Name ?? v.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static WorkspacePlugin? Find(string? id) =>
        id is null ? null : All().FirstOrDefault(p => p.Plugin?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true).Plugin;
}
