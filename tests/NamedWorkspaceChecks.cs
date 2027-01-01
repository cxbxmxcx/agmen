using System.IO;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

internal static class NamedWorkspaceChecks
{
    internal static void Run()
    {
        string family = AppPaths.FamilyName;
        string originalDirectory = AppPaths.DataDir;
        var first = new WorkspaceIdentity(family, " Research Notes ");
        var alternative = new WorkspaceIdentity(family, "research notes");
        var other = new WorkspaceIdentity(family, "Review");
        if (first.Instance != alternative.Instance || first.Instance == other.Instance || first.DataDir == other.DataDir
            || new WorkspaceIdentity(family + "-other", first.Name).Instance == first.Instance)
            throw new Exception("Workspace names must ignore case and distinguish families and workspaces.");
        if (new WorkspaceIdentity(family, "deFAult").DataDir != originalDirectory
            || new WorkspaceIdentity(family, "default").Instance != family)
            throw new Exception("Default must retain the existing data directory and single-instance identity.");
        if (NamedWorkspaces.RequestedName(["--workspace", "--open", "C:\\project"]) != null
            || NamedWorkspaces.RequestedName(["--workspace", " Research Notes ", "--open", "C:\\project"]) != first.Name)
            throw new Exception("Bare and named --workspace options must coexist with normal launch arguments.");
        foreach (var invalid in new[] { "", "..", "x/y", "--review", "x\\z", new string('q', 65) })
        {
            try { _ = WorkspaceIdentity.ValidateName(invalid); }
            catch (ArgumentException) { continue; }
            throw new Exception($"Accepted invalid workspace name '{invalid}'.");
        }

        Parallel.For(0, 12, i => NamedWorkspaces.Remember(i % 2 == 0 ? first : alternative));
        if (NamedWorkspaces.SavedNames().Count(n => n.Equals(first.Name, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new Exception("Concurrent launches created duplicate saved workspaces.");
        // A damaged name is written again, from the one that led to its folder.
        foreach (var damaged in new[] { "", new string('\0', 6), "Review" })
        {
            File.WriteAllText(Path.Combine(first.DataDir, "name.txt"), damaged);
            if (NamedWorkspaces.Remember(alternative).Instance != first.Instance || !NamedWorkspaces.SavedNames().Contains(alternative.Name))
                throw new Exception("A workspace with a damaged name must still open.");
        }
        File.WriteAllText(Path.Combine(first.DataDir, "name.txt"), first.Name);

        // What the command line asks for, with folders that still mean the same in another process.
        var requests = OpenRequest.Parse(["--workspace", "Research Notes", "--open", "sub", "--OPEN", "C:\\a b", "--open-agent", "antigravity", "C:\\c",
            "--open-agent", "nobody", "C:\\d", "--resume", "id-1", "--open"]);
        if (!requests.SequenceEqual([new(Path.Combine(Environment.CurrentDirectory, "sub")), new("C:\\a b"), new("C:\\c", "antigravity"), new(Resume: "id-1")]))
            throw new Exception("The sessions asked for on the command line came out wrong: " + string.Join(", ", requests));

        try
        {
            AppPaths.SelectWorkspace(first.Name);
            if (AppPaths.InstanceName != first.Instance || WorkspaceIdentity.FromEnvironment().Instance != first.Instance
                || AppPaths.OwnsGlobalHotkeys || AppPaths.IsDefaultWorkspace)
                throw new Exception("A named workspace did not pass its identity to hosted processes.");
            File.WriteAllText(AppPaths.PathOf("workspace-check.txt"), "research");
            AppPaths.SelectWorkspace(other.Name);
            if (File.Exists(AppPaths.PathOf("workspace-check.txt")) || AppPaths.InstanceName == first.Instance)
                throw new Exception("Workspace state crossed into a different name.");
            AppPaths.SelectWorkspace(alternative.Name);
            if (File.ReadAllText(AppPaths.PathOf("workspace-check.txt")) != "research")
                throw new Exception("Reopening a workspace did not recover its state.");
        }
        finally { AppPaths.SelectWorkspace(WorkspaceIdentity.DefaultName); }
        if (AppPaths.DataDir != originalDirectory || !AppPaths.IsDefaultWorkspace)
            throw new Exception("Reopening Default changed its data location.");
    }
}
