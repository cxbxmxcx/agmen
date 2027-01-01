using System.IO;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Hosting;

/// <summary>A session to open, asked for on the command line: a new one in <paramref name="Folder"/>, or the conversation <paramref name="Resume"/>.</summary>
public sealed record OpenRequest(string? Folder = null, string? Agent = null, string? Resume = null)
{
    /// <summary>
    /// <c>--open &lt;folder&gt;</c> starts a new Claude Code session there, <c>--open-agent &lt;agent&gt; &lt;folder&gt;</c>
    /// one of another agent, and <c>--resume &lt;session id&gt;</c> reopens a Claude Code conversation. Each can repeat.
    /// </summary>
    internal static List<OpenRequest> Parse(string[] args)
    {
        var requests = new List<OpenRequest>();
        for (int i = 0; i < args.Length; i++)
        {
            bool Is(string option, int values) => args[i].Equals(option, StringComparison.OrdinalIgnoreCase) && i + values < args.Length;
            if (Is("--open", 1)) requests.Add(new(Path.GetFullPath(args[++i])));
            else if (Is("--resume", 1)) requests.Add(new(Resume: args[++i]));
            else if (Is("--open-agent", 2))
            {
                var agent = args[++i];
                if (AgentProfiles.Parse(agent) is not null) requests.Add(new(Path.GetFullPath(args[++i]), agent));
                else Log.Write($"--open-agent {agent}: not an agent Agmen runs");
            }
        }
        return requests;
    }
}
