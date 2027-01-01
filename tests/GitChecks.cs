using System.IO;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Branches, remotes and trust in a repository, its worktrees and its submodules, from the files git writes.</summary>
internal static class GitChecks
{
    private const string First = "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Second = "2222222bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    internal static void Run()
    {
        var home = Directory.CreateDirectory(AppPaths.PathOf("git checks")).FullName;
        string main = Path.Combine(home, "app"), tree = Path.Combine(home, "trees", "try-it"), near = Path.Combine(main, ".trees", "near");
        string module = Path.Combine(main, "lib"), plain = Path.Combine(home, "notes"), broken = Path.Combine(home, "broken");

        Write(main, ".git/HEAD", "ref: refs/heads/main\n");
        Write(main, ".git/refs/heads/main", First + "\n");
        Write(main, ".git/packed-refs", $"# pack-refs with: peeled\n{Second} refs/heads/try/it\n");
        Write(main, ".git/config", "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://example.com/team/app.git\n");
        Write(main, "src/a.cs", "");
        // A worktree elsewhere with a full path in its pointer, and one inside with a relative path.
        Write(main, ".git/worktrees/try-it/HEAD", "ref: refs/heads/try/it\n");
        Write(main, ".git/worktrees/try-it/commondir", "../..\n");
        Write(tree, ".git", "gitdir: " + Path.Combine(main, ".git", "worktrees", "try-it").Replace('\\', '/') + "\n");
        Write(tree, "src/a.cs", "");
        Write(main, ".git/worktrees/near/HEAD", Second + "\n");
        Write(main, ".git/worktrees/near/commondir", "../..\n");
        Write(near, ".git", "gitdir: ../../.git/worktrees/near\n");
        // A submodule's git folder is under .git/modules, and it is a repository of its own.
        Write(main, ".git/modules/lib/HEAD", "ref: refs/heads/main\n");
        Write(main, ".git/modules/lib/refs/heads/main", Second + "\n");
        Write(module, ".git", "gitdir: ../.git/modules/lib\n");
        Write(plain, "todo.txt", "");
        Write(broken, ".git", "not a pointer\n");

        Same(("main", "1111111"), GitInfoReader.Read(Path.Combine(main, "src")), "A folder in a repository");
        Same(("try/it", "2222222"), GitInfoReader.Read(Path.Combine(tree, "src")), "A branch of a worktree, packed in the repository");
        Same(("detached", "2222222"), GitInfoReader.Read(near), "A detached worktree with a relative pointer");
        Same(("main", "2222222"), GitInfoReader.Read(module), "A submodule");
        Same((null, null), GitInfoReader.Read(plain), "A folder outside a repository");
        Same((null, null), GitInfoReader.Read(broken), "A .git file that isn't a pointer");
        Same(("https://example.com/team/app.git", "app"), GitInfoReader.ReadRemote(tree), "A worktree's remote");

        Same((main, main), GitInfoReader.Repository(Path.Combine(main, "src")), "A repository's own folder");
        Same((tree, main), GitInfoReader.Repository(Path.Combine(tree, "src")), "A worktree's main checkout");
        Same((near, main), GitInfoReader.Repository(near), "The main checkout of a worktree inside it");
        Same((module, module), GitInfoReader.Repository(module), "A submodule's own checkout");
        Same(null, GitInfoReader.Repository(plain), "No repository");

        // Codex saves its trust for the main checkout, with the folder in lower case.
        var config = Path.Combine(home, "config.toml");
        Trusts(false, main, "before it was trusted");
        Trusts(true, plain, "outside a repository, where Codex doesn't ask");
        File.WriteAllText(config, $"model = \"x\"\n\n[projects.'{main.ToLowerInvariant()}']\ntrust_level = \"trusted\"\n");
        foreach (var folder in new[] { main, Path.Combine(main, "src"), tree, Path.Combine(tree, "src"), near })
            Trusts(true, folder, "in a trusted repository");
        Trusts(false, module, "in a submodule of a trusted repository");
        Trusts(false, broken, "where .git is no pointer");
        File.WriteAllText(config, $"[projects.\"{tree.Replace(@"\", @"\\")}\"]\ntrust_level = \"trusted\"\n[projects.'{main}']\ntrust_level = \"untrusted\"\n");
        Trusts(true, tree, "in a worktree trusted by itself");
        Trusts(false, main, "in a repository the user doesn't trust");

        void Trusts(bool expected, string folder, string what)
        {
            if (AgentMonitor.CodexTrusts(folder, config) != expected)
                throw new Exception($"Codex {(expected ? "trusts" : "doesn't trust")} a folder {what}, but Agmen says otherwise: {folder}");
        }
    }

    private static void Same<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}.");
    }

    private static void Write(string root, string file, string text)
    {
        var path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
