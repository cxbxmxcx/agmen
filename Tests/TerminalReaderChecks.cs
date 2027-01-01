using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Threading;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Terminals that close while something reads them, as a screen reader or Grammarly does. Windows
/// Terminal's control frees a terminal its readers still hold, which ends the process, so a
/// failure here is this program crashing. Also that no process or terminal outlives its tab.
/// </summary>
internal static class TerminalReaderChecks
{
    internal static void Run()
    {
        Exception? failure = null;
        // A dispatcher runs only once on a thread, and other checks need the main one.
        var ui = new Thread(() =>
        {
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try { await Exercise(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        ui.SetApartmentState(ApartmentState.STA);
        // A program in a terminal writes to this program's output instead when that is redirected, so clear it for now.
        int[] streams = [-10, -11, -12];
        var handles = streams.Select(GetStdHandle).ToArray();
        foreach (int stream in streams) SetStdHandle(stream, IntPtr.Zero);
        ui.Start();
        ui.Join();
        foreach (var (stream, handle) in streams.Zip(handles)) SetStdHandle(stream, handle);
        if (failure is not null) throw new Exception("Closing a terminal that is being read failed.", failure);
        Console.WriteLine("Terminal reader checks passed.");
    }

    private static async Task Exercise()
    {
        var grid = new Grid();
        var window = new Window { Content = grid, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        window.Show();
        var read = new ConcurrentDictionary<IntPtr, TextPatternRange>();
        using var stop = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() => Read(read, stop.Token), TaskCreationOptions.LongRunning)).ToList();
        try
        {
            for (int round = 0; round < 4; round++)
            {
                var tabs = Enumerable.Range(0, 4).Select(i => new HostedTab(AppPaths.DataDir, null, knownTitle: $"read {i}")).ToList();
                foreach (var tab in tabs)
                    grid.Children.Add(tab.StartTerminal(Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /k echo read me"));
                var open = new List<(HostedTab Tab, IntPtr Window, EasyWindowsTerminalControl.TermPTY Console)>();
                foreach (var tab in tabs)
                {
                    await Until(() => tab.TerminalWindow != IntPtr.Zero, "a terminal's window");
                    var hwnd = tab.TerminalWindow;
                    open.Add((tab, hwnd, tab.Terminal!.ConPTYTerm));
                    for (int i = 0; await Task.Run(() => TerminalText.LastRows(hwnd, 20)) is not { } rows || !rows.Any(r => r.Contains("read me")); i++)
                    {
                        if (i == 200) throw new TimeoutException("A terminal's text couldn't be read.");
                        await Task.Delay(50);
                    }
                    read[hwnd] = await Task.Run(() => ((TextPattern)AutomationElement.FromHandle(hwnd).GetCurrentPattern(TextPattern.Pattern)).DocumentRange);
                }
                if (round == 0) await DraftWithoutKeys(open[0].Tab, open[0].Window);
                foreach (var (tab, _, _) in open)
                {
                    tab.ReleaseTerminal();
                    Check(tab.Terminal is null && tab.TerminalWindow == IntPtr.Zero, "A tab kept its terminal after it was released.");
                    await Task.Delay(15);
                }
                foreach (var (_, hwnd, console) in open)
                {
                    Check(await Task.Run(() => TerminalText.LastRows(hwnd, 20)) is null, "A closing terminal could still be read.");
                    await Until(() => !IsWindow(hwnd), "a closed terminal to be destroyed");
                    Check(!Running(console), "A process outlived its terminal.");
                }
            }
            Check(grid.Children.Count == 0, "A released terminal stayed in the window.");

            // A tab can close while its process is still being created.
            var early = new List<(int Wait, EasyWindowsTerminalControl.TermPTY Console)>();
            for (int wait = -1; wait <= 60; wait += 5)
            {
                var tab = new HostedTab(AppPaths.DataDir, null, knownTitle: "too soon");
                grid.Children.Add(tab.StartTerminal(Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /k echo too soon"));
                var console = tab.Terminal!.ConPTYTerm;
                if (wait >= 0) await Dispatcher.Yield(DispatcherPriority.Background);   // the process starts once the terminal has loaded
                if (wait > 0) await Task.Delay(wait);
                tab.ReleaseTerminal();
                early.Add((wait, console));
            }
            await Task.Delay(2000);
            foreach (var (wait, console) in early)
                Check(!Running(console), $"A process kept running after its tab had closed while it started ({wait} ms).");
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(readers);
            window.Close();
        }
    }

    private static void Read(ConcurrentDictionary<IntPtr, TextPatternRange> terminals, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            foreach (var (hwnd, held) in terminals)
            {
                TerminalText.LastRows(hwnd, 20);
                try { held.Clone().GetText(200); }   // text taken earlier belongs to the terminal too
                catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or TimeoutException) { }
            }
            Thread.Sleep(1);
        }
    }

    private static bool Running(EasyWindowsTerminalControl.TermPTY console)
    {
        try { return console.Process is { HasExited: false }; }
        catch (ArgumentException) { return false; }   // gone before anyone asked
    }

    private static async Task Until(Func<bool> condition, string expectation)
    {
        for (int i = 0; !condition(); i++)
        {
            if (i == 300) throw new TimeoutException($"Timed out waiting for {expectation}.");
            await Task.Delay(50);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Text that arrives without a key press, as from dictation, is a draft like any other.</summary>
    private static async Task DraftWithoutKeys(HostedTab tab, IntPtr window)
    {
        const uint character = 0x102;
        var drafts = typeof(HostedTab).GetField("_userDraft", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        PostMessage(window, character, '\b', 1);
        await Task.Delay(100);
        Check(drafts.GetValue(tab) is false, "A Backspace in an empty prompt became a draft.");
        PostMessage(window, character, 'd', 1);
        await Until(() => drafts.GetValue(tab) is true, "the draft that was dictated");
        tab.NoteUserKey(clearsInput: true);
        tab.Terminal!.ConPTYTerm.WriteToTerm("typed by Agmen");
        await Task.Delay(100);
        Check(drafts.GetValue(tab) is false, "What Agmen types itself became the user's draft.");
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, nint wide, nint large);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int stream);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int stream, IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);
}
