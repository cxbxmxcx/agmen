using System.Diagnostics;
using System.IO;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Updates: reading GitHub's answer, which copy updates itself, and the script that installs an
/// update. The script runs for real in a sandbox, with Start-Process replaced so that it launches
/// nothing: it must wait while Agmen still runs, install with the right options, and start each
/// recorded workspace again under its own name.
/// </summary>
internal static class UpdateChecks
{
    private const string Download = "https://github.com/cxbxmxcx/agmen/releases/download/v0.4.0/";

    internal static void Run()
    {
        var release = Updater.Parse(Release("v0.4.0", Download + "Agmen-Setup-x64.exe", "sha256:ABCDEF"));
        Check(release is { Tag: "v0.4.0", SetupSize: 59_000_000, SetupDigest: "abcdef" } && release.Version == new Version(0, 4, 0)
              && release.ChecksumUrl == Download + "Agmen-Setup-x64.exe.sha256", "a release with its installer");
        Check(Updater.Parse(Release("v0.4.0", Download + "Agmen-Setup-x64.exe", null, draft: true)) is null, "a draft");
        Check(Updater.Parse(Release("v0.4.0", Download + "Agmen-Setup-x64.exe", null, prerelease: true)) is null, "a prerelease");
        Check(Updater.Parse(Release("v0.4.0", "https://example.com/Agmen-Setup-x64.exe", null)) is null, "an installer from elsewhere");
        Check(Updater.Parse(Release("v0.4.0", "https://github.com/someone/else/releases/download/v0.4.0/Agmen-Setup-x64.exe", null)) is null,
            "an installer from another repository");
        Check(Updater.Parse(Release("v0.4.0", Download + "Agmen-Setup-x64.exe", null, checksum: false)) is null, "a release without a checksum");
        Check(Updater.Parse(Release("nightly", Download + "Agmen-Setup-x64.exe", null)) is null, "a tag that isn't a version");
        Check(Updater.Normalize(new Version(0, 3, 1, 0)) == new Version(0, 3, 1) && new Version(0, 3, 10) > Updater.Normalize(new Version(0, 3, 9, 0)),
            "version order");

        string install = @"C:\Users\someone\AppData\Local\Programs\Agmen";
        Check(Updater.IsInstalledCopy(install + @"\Agmen.exe", install + @"\") && !Updater.IsInstalledCopy(@"C:\src\Agmen\bin\Debug\Agmen.exe", install)
              && !Updater.IsInstalledCopy(install + @"\Agmen.exe", null), "which copy updates itself");

        var script = Updater.Script(@"C:\it's\Agmen.exe", @"C:\u\setup.exe", @"C:\u\restart", @"C:\u\apply.log", @"C:\u\setup.log", startup: false);
        Check(script.Contains(@"'C:\it''s\Agmen.exe'") && script.Contains("/TASKS=\"\"") && !script.Contains("{{"), "the script's quoting");

        OneCheckAtATime();
    }

    /// <summary>
    /// The lock around a check: work that ends on another thread releases it, as a download does,
    /// and so does work that fails. Until 0.4.4 that threw, and closed the whole workspace.
    /// </summary>
    private static void OneCheckAtATime()
    {
        var folder = Path.Combine(AppPaths.DataDir, "update-lock");
        for (int i = 0; i < 2; i++)
        {
            int started = 0, ended = 0;
            string? second = null;
            var first = OnItsOwnThread(() => Updater.OneAtATimeAsync(folder, async () =>
            {
                started = Environment.CurrentManagedThreadId;
                await EndOnAnotherThread();
                ended = Environment.CurrentManagedThreadId;
                second = await Updater.OneAtATimeAsync(folder, () => Task.FromResult("checked"), () => "busy");
                return "checked";
            }, () => "busy"));
            Check(first == "checked" && started != ended, "a check that ends on another thread");
            Check(second == "busy", "a second check while one runs");
        }

        bool failed = false;
        try
        {
            OnItsOwnThread(() => Updater.OneAtATimeAsync<string>(folder, async () =>
            {
                await EndOnAnotherThread();
                throw new InvalidDataException("the download failed");
            }, () => "busy"));
        }
        catch (InvalidDataException) { failed = true; }
        Check(failed, "a failed check's own error");
        Check(Updater.OneAtATimeAsync(folder, () => Task.FromResult("checked"), () => "busy").GetAwaiter().GetResult() == "checked",
            "a check after a failed one");
        Check(!File.Exists(Path.Combine(folder, "check.lock")), "the lock file is gone afterwards");
    }

    private static Task EndOnAnotherThread()
    {
        var done = new TaskCompletionSource();
        new Thread(() => { Thread.Sleep(50); done.SetResult(); }) { IsBackground = true }.Start();
        return done.Task;
    }

    /// <summary>Start work on a thread of its own, with no synchronization context to bring it back there.</summary>
    private static T OnItsOwnThread<T>(Func<Task<T>> work)
    {
        Task<T>? task = null;
        var thread = new Thread(() => { task = work(); ((IAsyncResult)task).AsyncWaitHandle.WaitOne(); }) { IsBackground = true };
        thread.Start();
        thread.Join();
        return task!.GetAwaiter().GetResult();
    }

    /// <summary>The script, run in a sandbox: it must wait for Agmen, then install and start the workspaces again.</summary>
    internal static void RunScript()
    {
        var sandbox = Directory.CreateDirectory(Path.Combine(AppPaths.DataDir, "update-script")).FullName;
        var restart = Directory.CreateDirectory(Path.Combine(sandbox, "restart")).FullName;
        // A stand-in for a running Agmen: ping, which waits quietly, under the installed name.
        var app = Path.Combine(sandbox, "Agmen.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), app);
        File.WriteAllLines(Path.Combine(restart, "Agmen-dev.txt"), ["Agmen-dev", "Default"]);
        File.WriteAllLines(Path.Combine(restart, "Agmen-ws-1.txt"), ["Agmen", "Research notes"]);
        var log = Path.Combine(sandbox, "apply.log");
        var launches = Path.Combine(sandbox, "launches.txt");
        var script = Path.Combine(sandbox, "apply.ps1");
        File.WriteAllText(script,
            "function Start-Process { param($FilePath, $ArgumentList, [switch]$Wait, [switch]$PassThru) "
            + $"Add-Content -LiteralPath '{launches}' -Value (\"$FilePath|$($ArgumentList -join ' ')|$env:AGMEN_INSTANCE|$env:AGMEN_WORKSPACE_NAME\"); "
            + "[pscustomobject]@{ ExitCode = 0 } }\n"
            + "$env:AGMEN_WORKSPACE_NAME = 'inherited'\n"
            + Updater.Script(app, @"C:\u\setup.exe", restart, log, @"C:\u\setup.log", startup: true));

        using var running = Process.Start(new ProcessStartInfo(app, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        using var apply = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            Thread.Sleep(3000);
            Check(!File.Exists(launches) && !apply.HasExited, "the script waits while Agmen runs");
            running.Kill();
            Check(apply.WaitForExit(30_000), "the script finishes once Agmen has exited");
        }
        finally
        {
            if (!running.HasExited) running.Kill();
            if (!apply.HasExited) apply.Kill();
        }
        var lines = File.ReadAllLines(launches);
        Check(lines.Length == 3, $"the script launched {lines.Length} things: {string.Join(" / ", lines)}");
        Check(lines[0].StartsWith(@"C:\u\setup.exe|/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /TASKS=""startup"" /LOG=""C:\u\setup.log""", StringComparison.Ordinal),
            "the installer and its options: " + lines[0]);
        Check(lines.Contains($"{app}|--workspace|Agmen-dev|") && lines.Contains($"{app}|--workspace \"Research notes\"|Agmen|"),
            "each workspace starts again under its own name: " + string.Join(" / ", lines.Skip(1)));
        Check(Directory.GetFiles(restart).Length == 0 && File.ReadAllText(log).Contains("installer exit code 0"), "the records are used up and the log says what happened");
    }

    private static string Release(string tag, string setupUrl, string? digest, bool draft = false, bool prerelease = false, bool checksum = true) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tag_name = tag, draft, prerelease, html_url = "https://github.com/cxbxmxcx/agmen/releases/tag/" + tag,
            assets = new object[]
            {
                new { name = "Agmen-Setup-x64.exe", browser_download_url = setupUrl, size = 59_000_000, digest },
                new { name = checksum ? "Agmen-Setup-x64.exe.sha256" : "notes.txt", browser_download_url = setupUrl + ".sha256", size = 86, digest = (string?)null },
            },
        });

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Update check failed: {what}.");
    }
}
