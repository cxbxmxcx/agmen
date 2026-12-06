using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Agmen.Plugins;

/// <summary>
/// <c>Agmen.exe --check-plugin &lt;folder&gt;</c>: load a plugin the way a workspace would and say
/// what it gives each session, or what is wrong with it. Exit code 0 when it loads, 1 when not.
/// </summary>
public static class PluginCheck
{
    public static int Run(string[] args)
    {
        AttachConsole(-1);   // Agmen is a windows app: show the result in the console it was started from
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: Agmen.exe --check-plugin <plugin folder>");
            return 2;
        }
        try
        {
            Console.Out.Write(Describe(WorkspacePlugin.Load(args[1])));
            Console.Out.Flush();
            return 0;
        }
        catch (Exception e) when (e is PluginError or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The plugin doesn't load: {e.Message}");
            return 1;
        }
    }

    /// <summary>What the plugin gives a workspace, in the words a plugin author checks it by.</summary>
    public static string Describe(WorkspacePlugin p)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{p.Label} {p.Version} ({p.Id}) loads.");
        if (p.Description.Length > 0) sb.AppendLine(p.Description);
        sb.AppendLine($"Folder: {p.Folder}");
        if (p.Capabilities.Count > 0) sb.AppendLine($"Capabilities: {string.Join(", ", p.Capabilities)}");
        sb.AppendLine();
        sb.AppendLine($"Primary: {(p.PrimaryInstructions.Length == 0 ? "no instructions" : $"{p.PrimaryInstructions.Length} characters of instructions")}; "
                      + $"skills: {(p.PrimarySkills.Count == 0 ? "none" : string.Join(", ", p.PrimarySkills))}");
        sb.AppendLine($"Roles ({p.Roles.Count}):");
        foreach (var r in p.Roles)
            sb.AppendLine($"  {r.Label} ({r.Id}): agents {(r.Agents.Count == 0 ? "any" : string.Join(", ", r.Agents.Select(Agents.AgentProfiles.Id)))}; "
                          + $"skills {(r.Skills.Count == 0 ? "none" : string.Join(", ", r.Skills))}; "
                          + $"{(r.Instructions.Length == 0 ? "no instructions" : $"{r.Instructions.Length} characters of instructions")}");
        sb.AppendLine($"Skills ({p.Skills.Count}):");
        var used = p.Roles.SelectMany(r => r.Skills).Concat(p.PrimarySkills).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in p.Skills.Values)
            sb.AppendLine($"  {s.Name}{(used.Contains(s.Name) ? "" : "  (no role or the primary gets it)")}");
        sb.AppendLine($"Workflow ({p.Stages.Count} stages):");
        foreach (var s in p.Stages)
            sb.AppendLine($"  {s.Id}: {s.Name}, by {(s.Role is null ? "the primary" : p.Role(s.Role)!.Label)}"
                          + (s.Approval ? s.Choose ? ", waits for the user to choose a result" : ", waits for the user's approval" : "")
                          + (s.Gate.Length > 0 ? $"; gate: {s.Gate}" : ""));
        return sb.ToString();
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
