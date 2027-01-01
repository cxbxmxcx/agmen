using System.Runtime.InteropServices;
using System.Windows.Interop;
using Agmen.Hosting;
using Agmen.Services;
using Point = System.Windows.Point;

namespace Agmen;

/// <summary>
/// Links in a session's terminal. Ctrl+click opens the web address or file path under the mouse,
/// as in Windows Terminal, a relative path from the session's folder; while Ctrl is held over a
/// link, the status bar says what a click opens. The terminal's text comes from UI Automation,
/// read off the UI thread.
/// </summary>
public partial class WorkspaceWindow
{
    private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_KEYUP = 0x0101;

    private string? _linkHint;
    private HostedTab? _linkHintTab;
    private bool _linkLookupBusy;
    private (HostedTab Tab, Point Screen)? _linkLookupNext;

    private void InitLinks() => LinkText.Report = Notice;

    /// <summary>The header's second line, its folder and any paths or addresses in it clickable.</summary>
    private void SetHeaderDetail(string text, string? folder)
    {
        LinkText.SetFolder(HeaderDetail, folder);
        LinkText.SetText(HeaderDetail, text);
    }

    /// <summary>The messages that make up a Ctrl+click on a link, or Ctrl held over one. True when a click was taken here.</summary>
    private bool OnLinkMessage(in MSG msg)
    {
        var tab = SelectedTab;
        bool ctrl = Down(VK_CONTROL) && !Down(VK_MENU);
        if (tab is not null && ctrl)
        {
            if (msg.message == WM_LBUTTONDOWN && tab.OwnsWindow(msg.hwnd))
            {
                _ = OpenLinkAsync(tab, ToScreen(msg.hwnd, msg.lParam));
                return true;   // a Ctrl+click opens a link and never starts a selection
            }
            if (msg.message == WM_MOUSEMOVE)
            {
                if (tab.OwnsWindow(msg.hwnd)) LookUpLinkHint(tab, ToScreen(msg.hwnd, msg.lParam));
                else ClearLinkHint();
                return false;
            }
            // Ctrl pressed, not repeating, with the mouse resting on the terminal.
            if (msg.message == WM_KEYDOWN && (msg.lParam.ToInt64() & (1L << 30)) == 0
                && GetCursorPos(out var cursor) && tab.OwnsWindow(WindowFromPoint(cursor)))
                LookUpLinkHint(tab, new Point(cursor.X, cursor.Y));
            return false;
        }
        if (msg.message is WM_MOUSEMOVE or WM_KEYUP) ClearLinkHint();
        return false;
    }

    private async Task OpenLinkAsync(HostedTab tab, Point screen)
    {
        var hwnd = tab.TerminalWindow;
        int columns = tab.TerminalColumns;
        var folder = tab.Cwd;
        if (hwnd == IntPtr.Zero) return;
        // Reading the terminal and opening the link can both take a moment; neither holds up the window.
        var problem = await Task.Run(() =>
        {
            var hit = TerminalText.At(hwnd, screen, columns);
            return hit is { } h && LinkOpener.At(h.Text, h.Column, folder) is { } link ? LinkOpener.Open(link, folder) : null;
        });
        if (problem is not null) Notice(problem);
    }

    private void LookUpLinkHint(HostedTab tab, Point screen)
    {
        if (_linkLookupBusy)
        {
            _linkLookupNext = (tab, screen);
            return;
        }
        _linkLookupBusy = true;
        _ = LinkHintAsync(tab, screen);
    }

    private async Task LinkHintAsync(HostedTab tab, Point screen)
    {
        try
        {
            var hwnd = tab.TerminalWindow;
            int columns = tab.TerminalColumns;
            var folder = tab.Cwd;
            var hint = hwnd == IntPtr.Zero ? null : await Task.Run(() =>
            {
                var hit = TerminalText.At(hwnd, screen, columns);
                return hit is { } h && LinkOpener.At(h.Text, h.Column, folder) is { } link ? Describe(LinkOpener.Resolve(link, folder)) : null;
            });
            // Ctrl was let go, another tab was chosen, or the mouse left the terminal while it was read.
            if (!Down(VK_CONTROL) || SelectedTab != tab || !GetCursorPos(out var cursor) || !tab.OwnsWindow(WindowFromPoint(cursor)))
                hint = null;
            if (hint != _linkHint || tab != _linkHintTab)
            {
                _linkHint = hint;
                _linkHintTab = hint is null ? null : tab;
                UpdateStatusBar(SelectedTab);
            }
        }
        finally
        {
            _linkLookupBusy = false;
            if (_linkLookupNext is { } next)
            {
                _linkLookupNext = null;
                LookUpLinkHint(next.Tab, next.Screen);
            }
        }
    }

    private void ClearLinkHint()
    {
        _linkLookupNext = null;
        if (_linkHint is null) return;
        _linkHint = null;
        _linkHintTab = null;
        UpdateStatusBar(SelectedTab);
    }

    /// <summary>What a Ctrl+click on a link does, for the status bar.</summary>
    internal static string Describe(LinkOpener.Target target) => target.Action switch
    {
        LinkOpener.Action.Browse => $"Ctrl+click opens {target.Location}",
        LinkOpener.Action.OpenFolder => $"Ctrl+click opens the folder {target.Location}",
        LinkOpener.Action.OpenFile => $"Ctrl+click opens {target.Location}",
        LinkOpener.Action.ShowFile => $"Ctrl+click shows {target.Location} in Explorer",
        LinkOpener.Action.Missing => $"No file or folder at {target.Location}",
        _ => $"Agmen doesn't open {target.Location} from a click",
    };

    private static Point ToScreen(IntPtr hwnd, IntPtr lParam)
    {
        long value = lParam.ToInt64();
        var point = new POINT { X = unchecked((short)(value & 0xFFFF)), Y = unchecked((short)((value >> 16) & 0xFFFF)) };
        ClientToScreen(hwnd, ref point);
        return new Point(point.X, point.Y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
}
