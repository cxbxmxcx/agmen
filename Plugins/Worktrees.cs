using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Agmen.Plugins;

/// <summary>
/// Git worktrees for a workflow in which several sessions work on the same repository at once.
/// Each gets its own folder and branch under the repository's .agmen-worktrees folder, which
/// git is told to ignore. A worktree is reused by name, so an agent that already trusts the
/// folder isn't asked again on the next run.
/// </summary>
public static class Worktrees
{
    public const string FolderName = ".agmen-worktrees";
    private static readonly Regex NamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$", RegexOptions.Compiled);

    public sealed record Created(string Folder, string Branch, string BaseCommit, bool Reused);

    /// <summary>How long git may take to check out a large repository into a new worktree.</summary>
    private static readonly TimeSpan CheckoutLimit = TimeSpan.FromMinutes(5);

    public static Created Create(string repo, string name) => Create(repo, name, CheckoutLimit);

    internal static Created Create(string repo, string name, TimeSpan limit)
    {
        if (!NamePattern.IsMatch(name)) throw new PluginError("A worktree name may use letters, digits, dots, dashes and underscores, up to 40 characters.");
        if (!Directory.Exists(repo)) throw new PluginError($"There's no folder at {repo}.");
        var top = Git(repo, "rev-parse", "--show-toplevel").Replace('/', '\\');
        if (Path.GetFileName(Path.GetDirectoryName(top.TrimEnd('\\')) ?? "") == FolderName)
            throw new PluginError("That folder is itself one of Agmen's worktrees. Give the repository it came from.");
        var baseCommit = Git(top, "rev-parse", "HEAD");
        var folder = Path.Combine(top, FolderName, name);

        // Keep the worktrees out of the repository's own status, without touching its .gitignore.
        var exclude = Path.GetFullPath(Path.Combine(top, Git(top, "rev-parse", "--git-path", "info/exclude")));
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var rule = "/" + FolderName + "/";
        if (!File.Exists(exclude) || !File.ReadLines(exclude).Any(l => l.Trim() == rule))
            File.AppendAllText(exclude, (File.Exists(exclude) && new FileInfo(exclude).Length > 0 ? "\n" : "") + rule + "\n");

        var branch = FreeBranch(top, "agmen/" + name);
        if (Directory.Exists(folder))
        {
            string own;
            try { own = Git(folder, "rev-parse", "--show-toplevel").Replace('/', '\\'); }
            catch (PluginError) { throw new PluginError($"{folder} exists but isn't a git worktree. Move it away first."); }
            if (!own.TrimEnd('\\').Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new PluginError($"{folder} exists but isn't a git worktree. Move it away first.");
            if (Git(folder, "status", "--porcelain").Length > 0)
                throw new PluginError($"The worktree {name} has uncommitted changes from an earlier run. Ask the user what to do with them first.");
            Git(folder, "switch", "--quiet", "-c", branch, baseCommit);
            return new Created(folder, branch, baseCommit, Reused: true);
        }
        try { Run(top, limit, "worktree", "add", "--quiet", "-b", branch, folder, baseCommit); }
        catch (PluginError)
        {
            // Half a worktree would look like one with uncommitted work the next time.
            Succeeds(top, "worktree", "remove", "--force", folder);
            if (Directory.Exists(folder)) try { Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Succeeds(top, "worktree", "prune");
            Succeeds(top, "branch", "-D", branch);
            throw;
        }
        return new Created(folder, branch, baseCommit, Reused: false);
    }

    /// <summary>How far a worktree has moved from where it started, counting uncommitted work: "4 files, +120 −8".</summary>
    public static string? Changes(string folder, string baseCommit)
    {
        try
        {
            var stat = Git(folder, "diff", "--shortstat", baseCommit);
            var untracked = Git(folder, "ls-files", "--others", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            int files = Number(stat, @"(\d+) files? changed"), added = Number(stat, @"(\d+) insertion"), removed = Number(stat, @"(\d+) deletion");
            files += untracked;
            if (files == 0) return "no changes yet";
            return $"{files} file{(files == 1 ? "" : "s")}, +{added} −{removed}" + (untracked > 0 ? $" ({untracked} new)" : "");
        }
        catch (Exception e) when (e is PluginError or IOException or InvalidOperationException) { return null; }

        static int Number(string text, string pattern) => Regex.Match(text, pattern) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
    }

    private static string FreeBranch(string top, string wanted)
    {
        for (int n = 1; n < 100; n++)
        {
            var name = n == 1 ? wanted : $"{wanted}-{n}";
            if (!Succeeds(top, "rev-parse", "--verify", "--quiet", "refs/heads/" + name)) return name;
        }
        throw new PluginError($"Too many branches named {wanted}. Delete some old ones first.");
    }

    private static bool Succeeds(string dir, params string[] args)
    {
        try { Git(dir, args); return true; }
        catch (PluginError) { return false; }
    }

    internal static string Git(string dir, params string[] args) => Run(dir, TimeSpan.FromSeconds(30), args);

    private static string Run(string dir, TimeSpan limit, params string[] args)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(dir);
        foreach (var a in args) start.ArgumentList.Add(a);
        Process process;
        try { process = Process.Start(start) ?? throw new PluginError("git didn't start."); }
        catch (System.ComponentModel.Win32Exception) { throw new PluginError("git isn't installed or isn't on PATH."); }
        using (process)
        {
            process.StandardInput.Close();   // git must not wait on whatever input this process has
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(limit))
            {
                // git runs the checkout of a new worktree as a process of its own.
                try { process.Kill(entireProcessTree: true); process.WaitForExit(5_000); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { /* it has just ended */ }
                throw new PluginError($"git {args[0]} took more than {(limit.TotalMinutes >= 1 ? $"{limit.TotalMinutes:0} minutes" : $"{limit.TotalSeconds:0} seconds")}, so Agmen stopped it.");
            }
            if (process.ExitCode != 0)
                throw new PluginError($"git {args[0]} failed: {error.Result.Trim()}");
            return output.Result.Trim();
        }
    }
}
