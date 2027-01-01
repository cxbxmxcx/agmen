using System.IO;

namespace Agmen.Services;

/// <summary>
/// Reads the current branch and commit for a working directory straight from
/// .git files — no git.exe processes, cheap enough to run every poll.
/// </summary>
public static class GitInfoReader
{
    public static (string? Branch, string? Commit) Read(string cwd)
    {
        try
        {
            if (Find(cwd) is not { } git) return (null, null);
            string headFile = Path.Combine(git.GitDir, "HEAD");
            if (!File.Exists(headFile)) return (null, null);
            string head = File.ReadAllText(headFile).Trim();

            if (!head.StartsWith("ref:"))
                return ("detached", Short(head));

            string refName = head[4..].Trim(); // e.g. refs/heads/main
            string branch = refName.StartsWith("refs/heads/") ? refName["refs/heads/".Length..] : refName;

            string refFile = Path.Combine(git.CommonDir, refName.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(refFile))
                return (branch, Short(File.ReadAllText(refFile).Trim()));

            string packed = Path.Combine(git.CommonDir, "packed-refs");
            if (File.Exists(packed))
                foreach (var line in File.ReadLines(packed))
                    if (line.Length > 41 && line.EndsWith(" " + refName, StringComparison.Ordinal))
                        return (branch, Short(line[..40]));

            return (branch, null);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// The origin remote's url and the repository name in it, read from .git/config. Handles
    /// https and ssh urls, including the …/_git/Repo form Azure Repos uses.
    /// </summary>
    public static (string? Url, string? Repository) ReadRemote(string cwd)
    {
        var remotes = ReadRemotes(cwd);
        var origin = remotes.FirstOrDefault(r => r.Name == "origin");
        if (origin.Url is null && remotes.Count > 0) origin = remotes[0];
        return (origin.Url, origin.Repository);
    }

    /// <summary>
    /// Every remote in .git/config. A clone can have more than one, such as an origin and a mirror.
    /// </summary>
    public static List<(string Name, string Url, string? Repository)> ReadRemotes(string cwd)
    {
        var result = new List<(string, string, string?)>();
        try
        {
            if (Find(cwd) is not { } git) return result;
            var config = Path.Combine(git.CommonDir, "config");
            if (!File.Exists(config)) return result;
            string? remote = null;
            foreach (var raw in File.ReadLines(config))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    // [remote "origin"]
                    var m = System.Text.RegularExpressions.Regex.Match(line, "^\\[remote\\s+\"([^\"]+)\"\\]");
                    remote = m.Success ? m.Groups[1].Value : null;
                    continue;
                }
                if (remote is null || !line.StartsWith("url", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                var value = line[(eq + 1)..].Trim();
                if (value.Length > 0) result.Add((remote, value, RepositoryName(value)));
            }
        }
        catch (Exception) { /* unreadable config: no remotes */ }
        return result;
    }

    /// <summary>
    /// The top folder of the repository that holds this folder, and that of its main checkout.
    /// They differ in a git worktree. Null outside a repository.
    /// </summary>
    public static (string Root, string Main)? Repository(string folder)
    {
        try
        {
            if (Find(folder) is not { } git) return null;
            bool worktree = git.CommonDir != git.GitDir && Path.GetFileName(git.CommonDir) == ".git";
            return (git.Root, worktree ? Path.GetDirectoryName(git.CommonDir)! : git.Root);
        }
        catch (Exception) { return null; }   // an unreadable folder counts as outside a repository
    }

    /// <summary>
    /// The checkout that holds a folder: its top folder, its git folder, and the git folder with
    /// the refs and the config, which a worktree shares with its repository ("commondir").
    /// </summary>
    private static (string Root, string GitDir, string CommonDir)? Find(string folder)
    {
        for (string? dir = folder; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git)) return (dir, git, git);
            if (!File.Exists(git)) continue;
            // In a worktree and in a submodule, .git is a file that points at the real git folder.
            var pointer = File.ReadAllText(git).Trim();
            if (!pointer.StartsWith("gitdir:", StringComparison.Ordinal)) return (dir, git, git);
            var gitDir = Path.GetFullPath(Path.Combine(dir, pointer["gitdir:".Length..].Trim()));
            var common = Path.Combine(gitDir, "commondir");
            return (dir, gitDir, File.Exists(common) ? Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(common).Trim())) : gitDir);
        }
        return null;
    }

    private static string? RepositoryName(string url)
    {
        var u = url.TrimEnd('/');
        if (u.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) u = u[..^4];
        int git = u.IndexOf("/_git/", StringComparison.OrdinalIgnoreCase);
        if (git >= 0) return Uri.UnescapeDataString(u[(git + "/_git/".Length)..].Split('/')[0]);
        int cut = Math.Max(u.LastIndexOf('/'), u.LastIndexOf(':'));
        return cut >= 0 && cut < u.Length - 1 ? Uri.UnescapeDataString(u[(cut + 1)..]) : null;
    }

    private static string Short(string hash) => hash.Length >= 7 ? hash[..7] : hash;
}
