using System.IO;
using System.Text;
using System.Text.Json;

namespace Agmen.Services;

/// <summary>
/// The files Agmen keeps. A crash or a power cut leaves the old text or the new one, never half of
/// it, and a file that gets damaged all the same gives way to the copy beside it, if it has one.
/// </summary>
internal static class SafeFile
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static void Save<T>(string path, T value, bool backup = false) =>
        Write(path, JsonSerializer.Serialize(value, Indented), backup);

    /// <summary>What <see cref="Save"/> wrote, or its backup when that is damaged. Null when there is nothing to read.</summary>
    internal static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        bool damaged = false;
        T? value = null;
        if (Try(() => value = JsonSerializer.Deserialize<T>(Read(path)))) return value;

        var backup = path + ".bak";
        if (damaged) Try(() => File.Copy(path, path + ".corrupt", overwrite: true));   // to look at
        if (File.Exists(backup)) Try(() => value = JsonSerializer.Deserialize<T>(Read(backup)));
        if (damaged && value is not null) Try(() => File.Copy(backup, path, overwrite: true));   // or the next save would back up the damaged one
        return value;

        bool Try(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                damaged |= ex is JsonException;
                Log.Write($"{Path.GetFileName(path)}: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Give a file this text, unless it has it already. A backup keeps what it held before, as .bak.</summary>
    internal static void Write(string path, string text, bool backup = false)
    {
        // Settings kept elsewhere, such as in a repository, are often a link here. It stays one.
        if (File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName;
        if (File.Exists(path) && Read(path) == text) return;
        Place(path, text, temporary => Patiently(() =>
        {
            if (backup && File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
            File.Move(temporary, path, overwrite: true);
            return true;
        }));
    }

    /// <summary>Write a file that isn't there yet. When several processes do, the first one's stays.</summary>
    internal static void Create(string path, string text) => Place(path, text, temporary =>
    {
        try { File.Move(temporary, path); }
        catch (IOException) when (File.Exists(path)) { /* another one was first */ }
    });

    internal static string Read(string path) => Patiently(() => File.ReadAllText(path));

    private static void Place(string path, string text, Action<string> place)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(text));
                file.Flush(flushToDisk: true);   // or Windows may record the new name before the text
            }
            place(temporary);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>A virus scanner, a backup or another copy of Agmen can hold a file for a moment.</summary>
    private static T Patiently<T>(Func<T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException
                                       && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(25); }
        }
    }
}
