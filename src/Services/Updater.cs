using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Agmen.Services;

/// <summary>A release of Agmen on GitHub, with its installer and the installer's checksums.</summary>
internal sealed record UpdateRelease(Version Version, string Tag, string PageUrl, string SetupUrl, long SetupSize,
                                     string? SetupDigest, string ChecksumUrl);

/// <summary>
/// Keeps the installed Agmen up to date. A copy running from the installed folder checks GitHub's
/// latest release now and then, downloads a newer installer in the background, and keeps it only
/// when it matches both the release's checksum file and GitHub's own digest. Nothing changes
/// until the user chooses to restart: then every workspace running from the installation saves
/// and exits, a script runs the installer silently, and the same workspaces start again.
/// </summary>
internal static class Updater
{
    internal const string Repository = "cxbxmxcx/agmen";
    private const string SetupName = "Agmen-Setup-x64.exe";
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    /// <summary>Per user, shared by every workspace: the downloaded installer, settings and restart records.</summary>
    internal static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Agmen", "updates");

    internal static Version Current => Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    // ------------------------------------------------------------ which copy updates

    /// <summary>Only the installed copy updates itself: never a dev build, a test copy or a build run from source.</summary>
    internal static bool Eligible => !AppPaths.IsDev && IsInstalledCopy(Environment.ProcessPath, InstalledFolder());

    internal static bool IsInstalledCopy(string? exe, string? installFolder) =>
        exe is not null && installFolder is { Length: > 0 }
        && string.Equals(Path.GetFullPath(Path.GetDirectoryName(exe)!).TrimEnd('\\'), Path.GetFullPath(installFolder).TrimEnd('\\'),
                         StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the installer put Agmen, from its uninstall entry.</summary>
    internal static string? InstalledFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Agmen_is1");
            return key?.GetValue("InstallLocation") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    // ------------------------------------------------------------ settings and the staged installer

    internal sealed class Settings
    {
        public bool Check { get; set; } = true;
        public DateTimeOffset? LastCheck { get; set; }
    }

    /// <summary>An installer downloaded and verified, ready for the next restart.</summary>
    internal sealed record Staged(string Version, string Setup, string PageUrl);

    internal static Settings LoadSettings() => Read<Settings>("settings.json") ?? new Settings();
    internal static void SaveSettings(Settings settings) => Write("settings.json", settings);

    /// <summary>The installer staged for a version newer than this one, if any workspace downloaded one.</summary>
    internal static Staged? ReadyUpdate()
    {
        var staged = Read<Staged>("staged.json");
        if (staged is null || !File.Exists(staged.Setup) || !System.Version.TryParse(staged.Version, out var v)) return null;
        return Normalize(v) > Current ? staged : null;
    }

    // ------------------------------------------------------------ checking and downloading

    /// <summary>
    /// Check for a newer release, at most every few hours across all workspaces, and download and
    /// verify its installer. Returns the update ready to install, if there is one, and whether
    /// this call is the one that downloaded it, which is the workspace that announces it.
    /// </summary>
    internal static async Task<(Staged? Ready, bool New)> CheckAsync(bool force, CancellationToken cancel = default)
    {
        if (!Eligible) return (null, false);
        try
        {
            return await OneAtATimeAsync(Folder, () => CheckNowAsync(force, cancel), () => (ReadyUpdate(), false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException
                                       or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Write($"update: check failed: {ex.Message}");
            return (ReadyUpdate(), false);
        }
    }

    private static async Task<(Staged? Ready, bool New)> CheckNowAsync(bool force, CancellationToken cancel)
    {
        var settings = LoadSettings();
        if (!force && (!settings.Check || settings.LastCheck is { } last && DateTimeOffset.Now - last < CheckEvery)) return (ReadyUpdate(), false);

        using var http = Client();
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancel);
        settings.LastCheck = DateTimeOffset.Now;
        SaveSettings(settings);
        if (Parse(json) is not { } release || release.Version <= Current)
        {
            Log.Write($"update: {Current} is the latest");
            return (null, false);
        }
        bool known = ReadyUpdate()?.Version == release.Version.ToString();
        return (await StageAsync(http, release, cancel), !known);
    }

    /// <summary>
    /// Run work that only one workspace does at a time, or <paramref name="otherwise"/> while
    /// another one does it. The lock is an open file, not a mutex: only the thread that took a
    /// mutex can release it, and work that awaits ends on another thread. Windows closes the file,
    /// and so frees the lock, even when the workspace that holds it dies.
    /// </summary>
    internal static async Task<T> OneAtATimeAsync<T>(string folder, Func<Task<T>> work, Func<T> otherwise)
    {
        Directory.CreateDirectory(folder);
        FileStream gate;
        try
        {
            gate = new FileStream(Path.Combine(folder, "check.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                                  FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return otherwise(); }
        using (gate) return await work();
    }

    /// <summary>The latest release from GitHub's answer, when it's a finished release that has the installer.</summary>
    internal static UpdateRelease? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Bool(root, "draft") || Bool(root, "prerelease")) return null;
        var tag = Str(root, "tag_name");
        if (tag is null || !System.Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        JsonElement? setup = null, checksum = null;
        foreach (var asset in assets.EnumerateArray())
            switch (Str(asset, "name"))
            {
                case SetupName: setup = asset; break;
                case SetupName + ".sha256": checksum = asset; break;
            }
        if (setup is not { } s || checksum is not { } c) return null;
        var setupUrl = Str(s, "browser_download_url");
        var checksumUrl = Str(c, "browser_download_url");
        if (!FromGitHub(setupUrl) || !FromGitHub(checksumUrl)) return null;
        long size = s.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : -1;
        var digest = Str(s, "digest") is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d[7..].ToLowerInvariant() : null;
        return new UpdateRelease(Normalize(version), tag, Str(root, "html_url") ?? $"https://github.com/{Repository}/releases/tag/{tag}",
                                 setupUrl!, size, digest, checksumUrl!);
    }

    private static async Task<Staged?> StageAsync(HttpClient http, UpdateRelease release, CancellationToken cancel)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Folder, release.Version.ToString())).FullName;
        var setup = Path.Combine(folder, SetupName);
        var checksumText = await http.GetStringAsync(release.ChecksumUrl, cancel);
        var expected = checksumText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
        if (expected is not { Length: 64 } || release.SetupDigest is { } digest && digest != expected)
            throw new InvalidDataException($"the checksums of {release.Tag} don't agree");

        if (!File.Exists(setup) || Sha256(setup) != expected)
        {
            Log.Write($"update: downloading {release.Tag}");
            var part = setup + ".part";
            await using (var source = await http.GetStreamAsync(release.SetupUrl, cancel))
            await using (var target = File.Create(part))
                await source.CopyToAsync(target, cancel);
            if (release.SetupSize >= 0 && new FileInfo(part).Length != release.SetupSize || Sha256(part) != expected)
            {
                File.Delete(part);
                throw new InvalidDataException($"the downloaded installer of {release.Tag} doesn't match its checksum");
            }
            File.Move(part, setup, overwrite: true);
        }
        var staged = new Staged(release.Version.ToString(), setup, release.PageUrl);
        Write("staged.json", staged);
        Log.Write($"update: {release.Tag} is downloaded and verified, ready to install");
        return staged;
    }

    // ------------------------------------------------------------ restarting into the update

    /// <summary>Every workspace running from the installation waits on this; it is set to make them all exit for the update.</summary>
    internal static EventWaitHandle ExitSignal() =>
        new(false, EventResetMode.ManualReset, @"Local\Agmen_UpdateExit_" + Hash(Path.GetDirectoryName(Environment.ProcessPath) ?? ""));

    private static string RestartFolder => Path.Combine(Folder, "restart");

    /// <summary>Record this workspace, so the update starts it again: its family and its name.</summary>
    internal static void RememberToRestart()
    {
        Directory.CreateDirectory(RestartFolder);
        File.WriteAllLines(Path.Combine(RestartFolder, AppPaths.InstanceName + ".txt"), [AppPaths.FamilyName, AppPaths.WorkspaceName]);
    }

    /// <summary>
    /// Start the update: write the script that waits for every workspace to exit, runs the
    /// installer and starts them again, start it hidden, and tell the other workspaces to exit.
    /// The caller then saves and exits too.
    /// </summary>
    internal static void BeginRestart(Staged staged)
    {
        var app = Environment.ProcessPath ?? throw new IOException("Could not find the Agmen executable.");
        var folder = Path.GetDirectoryName(staged.Setup)!;
        var script = Path.Combine(folder, "apply.ps1");
        File.WriteAllText(script, Script(app, staged.Setup, RestartFolder, Path.Combine(folder, "apply.log"),
            Path.Combine(folder, "setup.log"), ProblemFile, StartsAtSignIn(app)), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        RememberToRestart();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script })
            start.ArgumentList.Add(arg);
        using (Process.Start(start)) { }
        using var signal = ExitSignal();
        signal.Set();
        Log.Write($"update: restarting into {staged.Version}");
    }

    /// <summary>Whether Agmen starts at sign-in now, so the installer keeps that choice.</summary>
    private static bool StartsAtSignIn(string app)
    {
        var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Agmen.lnk");
        if (!File.Exists(link)) return false;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string target = shell.CreateShortcut(link).TargetPath;
            return string.Equals(Path.GetFullPath(target), Path.GetFullPath(app), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return true; }   // can't read it: keep it, as the installer would
    }

    private static string ProblemFile => Path.Combine(Folder, "problem.txt");

    /// <summary>Why the last update didn't install, told once: to the first workspace that asks after the restart.</summary>
    internal static string? TakeProblem()
    {
        try
        {
            if (!File.Exists(ProblemFile)) return null;
            var problem = File.ReadAllText(ProblemFile).Trim();
            File.Delete(ProblemFile);
            return problem.Length == 0 ? null : problem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The script that applies an update: it waits up to <paramref name="limit"/> seconds for every
    /// process of the installed Agmen to exit, and installs only if they all did; then it starts each
    /// recorded workspace again, on the new version or, if the install didn't happen, on the old one,
    /// which finds the reason in <paramref name="problem"/>. An agent the user started outside Agmen may
    /// keep a tool server of the installed copy running, which does nothing there: when only those
    /// are left after <paramref name="grace"/> seconds, the script stops them.
    /// </summary>
    internal static string Script(string app, string setup, string restartFolder, string log, string setupLog, string problem, bool startup,
                                  int limit = 180, int grace = 10) => $$"""
        $ErrorActionPreference = 'Continue'
        $app = {{Quote(app)}}
        $log = {{Quote(log)}}
        function Note($text) { Add-Content -LiteralPath $log -Value ("{0:u} {1}" -f (Get-Date), $text) }
        Note 'waiting for every Agmen workspace to exit'
        $since = Get-Date
        $problem = ''
        while ($true) {
            $running = @(Get-Process -Name Agmen -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $app })
            if ($running.Count -eq 0) { break }
            $waited = ((Get-Date) - $since).TotalSeconds
            if ($waited -gt {{limit}}) { $problem = 'Agmen was still running {{limit}} seconds after its workspaces were asked to close.'; break }
            if ($waited -gt {{grace}}) {
                $servers = @(Get-CimInstance Win32_Process -Filter "Name = 'Agmen.exe'" -ErrorAction SilentlyContinue |
                    Where-Object { $_.CommandLine -match '\s--mcp\s*$' } | ForEach-Object { [int]$_.ProcessId })
                if (@($running | Where-Object { $servers -notcontains $_.Id }).Count -eq 0) {
                    Note ('stopping ' + $running.Count + ' tool servers that agents outside Agmen started')
                    $running | Stop-Process -Force -ErrorAction SilentlyContinue
                }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $problem) {
            $setup = Start-Process -FilePath {{Quote(setup)}} -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/TASKS="{{(startup ? "startup" : "")}}"', ('/LOG="' + {{Quote(setupLog)}} + '"')) -Wait -PassThru
            Note ('installer exit code ' + $setup.ExitCode)
            if ($setup.ExitCode -ne 0) { $problem = 'The installer stopped with code ' + $setup.ExitCode + '.' }
        }
        if ($problem) {
            Note ('not updated: ' + $problem)
            Set-Content -LiteralPath {{Quote(problem)}} -Value $problem -Encoding UTF8
        }
        foreach ($record in Get-ChildItem -LiteralPath {{Quote(restartFolder)}} -Filter '*.txt' -ErrorAction SilentlyContinue) {
            $lines = @(Get-Content -LiteralPath $record.FullName)
            Remove-Item -LiteralPath $record.FullName
            if ($lines.Count -lt 1 -or -not $lines[0]) { continue }
            $env:AGMEN_INSTANCE = $lines[0]
            Remove-Item Env:AGMEN_WORKSPACE_FAMILY, Env:AGMEN_WORKSPACE_NAME -ErrorAction SilentlyContinue
            $arguments = @('--workspace')
            if ($lines.Count -gt 1 -and $lines[1] -and $lines[1] -ne 'Default') { $arguments += ('"' + $lines[1] + '"') }
            Start-Process -FilePath $app -ArgumentList $arguments
            Note ('started ' + $lines[0] + ' ' + ($lines | Select-Object -Skip 1 -First 1))
            Start-Sleep -Milliseconds 700
        }
        Note 'done'
        """;

    // ------------------------------------------------------------ helpers

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Agmen/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private static bool FromGitHub(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith($"/{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase);

    internal static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())))[..16];

    private static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

    private static T? Read<T>(string name) where T : class => SafeFile.Load<T>(Path.Combine(Folder, name));

    private static void Write<T>(string name, T value) => SafeFile.Save(Path.Combine(Folder, name), value);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
