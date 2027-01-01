using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Launch the production GUI from a caller with pipes, then inspect all three handles
/// inside a real ConPTY tab. Interactive CLIs rely on these handles to detect the terminal.</summary>
internal static class RedirectedTerminalChecks
{
    private const int NotLogged = 3;

    private static string TestExe => Path.Combine(AppContext.BaseDirectory, "Agmen.Tests.exe");

    internal static void Run()
    {
        string marker = AppPaths.PathOf("terminal-handles.txt");
        var start = new ProcessStartInfo(TestExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add("--terminal-stdio-host");
        start.ArgumentList.Add(marker);
        using var host = Process.Start(start)!;
        host.StandardInput.Close();
        var output = host.StandardOutput.ReadToEndAsync();
        var errors = host.StandardError.ReadToEndAsync();
        if (!host.WaitForExit(20000))
        {
            host.Kill(entireProcessTree: true);
            throw new TimeoutException("The GUI terminal check did not complete.");
        }
        Task.WaitAll(output, errors);
        if (host.ExitCode == NotLogged) throw new Exception("Agmen went on after an error that nothing caught, but its log doesn't show it.");
        if (host.ExitCode != 0 || !File.Exists(marker))
            throw new Exception($"The redirected GUI did not start its terminal child. {errors.Result}");
        string redirects = File.ReadAllText(marker);
        if (redirects != "False,False,False")
            throw new Exception($"A hosted agent inherited redirected stdin, stdout or stderr: {redirects}.");
    }

    /// <summary>
    /// Codex's state announcements reach Agmen through the pseudoconsole: a stand-in in a Codex tab
    /// prints them, split across writes as a busy terminal may, and the tab reports each one.
    /// </summary>
    internal static void RunCodexState()
    {
        string marker = AppPaths.PathOf("codex-state.txt");
        var start = new ProcessStartInfo(TestExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add("--codex-state-host");
        start.ArgumentList.Add(marker);
        using var host = Process.Start(start)!;
        host.StandardInput.Close();
        var output = host.StandardOutput.ReadToEndAsync();
        var errors = host.StandardError.ReadToEndAsync();
        if (!host.WaitForExit(30000))
        {
            host.Kill(entireProcessTree: true);
            throw new TimeoutException("The Codex state check did not complete.");
        }
        Task.WaitAll(output, errors);
        string seen = File.Exists(marker) ? File.ReadAllText(marker) : "nothing";
        if (seen != "busy,waiting,idle")
            throw new Exception($"A Codex tab read its terminal's states as {seen}, not busy,waiting,idle. {errors.Result}");
    }

    /// <summary>The stand-in: one state, then waits for the tab to take it before the next.</summary>
    internal static void RunCodexStateChild(string marker)
    {
        foreach (var (body, step) in new[] { ("state=working:app=codex", 1), ("state=blocked:app=codex:kind=permission", 2), ("state=done:app=codex", 3) })
        {
            var text = "\x1b]7501;" + body + "\x07";
            Console.Out.Write("output " + text[..9]);
            Console.Out.Flush();
            Thread.Sleep(100);
            Console.Out.Write(text[9..] + " more output\r\n");
            Console.Out.Flush();
            var wait = Stopwatch.StartNew();
            while (!File.Exists(marker + "." + step) && wait.Elapsed < TimeSpan.FromSeconds(5)) Thread.Sleep(20);
        }
    }

    internal static void RunCodexStateHost(string marker)
    {
        Aside.Keep();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            var tab = new HostedTab(Path.GetDirectoryName(marker)!, null, agent: Agmen.Agents.AgentKind.Codex);
            var probe = new Window();
            var seen = new List<string>();
            try
            {
                probe.Content = tab.StartTerminal($"\"{TestExe}\" --codex-state-child \"{marker}\"");
                probe.Show();
                var elapsed = Stopwatch.StartNew();
                while (seen.Count < 3 && elapsed.Elapsed < TimeSpan.FromSeconds(15))
                {
                    if (tab.AgentRef().TerminalStatus is { } status && (seen.Count == 0 || seen[^1] != status))
                    {
                        seen.Add(status);
                        File.WriteAllText(marker + "." + seen.Count, status);
                    }
                    await Task.Delay(20);
                }
                File.WriteAllText(marker, string.Join(",", seen));
            }
            finally
            {
                tab.ReleaseTerminal();
                probe.Close();
                Application.Current.Shutdown();
            }
        }, DispatcherPriority.Background);
        Environment.ExitCode = Agmen.Program.Main(["--workspace", "Codex state check"]);
    }

    internal static void RunHost(string marker)
    {
        Aside.Keep();
        // Exercise Program.Main, including mode selection, without depending on an installed agent.
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            var tab = new HostedTab(Path.GetDirectoryName(marker)!, null);
            var probe = new Window();
            bool logged = false;
            try
            {
                // An error that nothing catches must not end Agmen, and its sessions with it.
                _ = Dispatcher.CurrentDispatcher.BeginInvoke(() => throw new InvalidOperationException("thrown by the check"));
                probe.Content = tab.StartTerminal($"\"{TestExe}\" --terminal-stdio-child \"{marker}\"");
                probe.Show();
                var elapsed = Stopwatch.StartNew();
                while (!File.Exists(marker) && elapsed.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(50);
                logged = File.ReadAllText(AppPaths.PathOf("agmen.log")).Contains("unexpected error: System.InvalidOperationException: thrown by the check");
            }
            finally
            {
                tab.ReleaseTerminal();
                probe.Close();
                Application.Current.Shutdown(logged ? 0 : NotLogged);
            }
        }, DispatcherPriority.Background);
        Environment.ExitCode = Agmen.Program.Main(["--workspace", "Terminal check"]);
    }
}
