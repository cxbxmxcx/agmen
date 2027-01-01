using System.Runtime.InteropServices;

namespace Agmen.Tests;

/// <summary>
/// Keeps the windows that checks open away from whoever is using the PC: each goes beyond the
/// screens, and off the taskbar, just before it shows, and none takes the keyboard.
/// </summary>
internal static class Aside
{
    private const int WH_CALLWNDPROC = 4, WH_CBT = 5, HCBT_ACTIVATE = 5, WM_WINDOWPOSCHANGING = 0x46;
    private const int GWL_STYLE = -16, WS_CHILD = 0x40000000, GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    // Windows holds only pointers to these, so the fields keep them alive.
    private static readonly HookProc OnMessage = (code, wParam, lParam) =>
    {
        if (code >= 0 && Marshal.PtrToStructure<Message>(lParam) is { Id: WM_WINDOWPOSCHANGING } m
            && (Marshal.PtrToStructure<Position>(m.LParam).Flags & SWP_SHOWWINDOW) != 0) MoveAway(m.Window);
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    };
    private static readonly HookProc OnEvent = (code, wParam, lParam) =>
        code == HCBT_ACTIVATE ? 1 : CallNextHookEx(IntPtr.Zero, code, wParam, lParam);

    /// <summary>For every window this thread opens from now on.</summary>
    internal static void Keep()
    {
        if (SetWindowsHookEx(WH_CALLWNDPROC, OnMessage, IntPtr.Zero, GetCurrentThreadId()) == IntPtr.Zero
            || SetWindowsHookEx(WH_CBT, OnEvent, IntPtr.Zero, GetCurrentThreadId()) == IntPtr.Zero)
            throw new InvalidOperationException("The windows of these checks can't be kept off the screen.");
    }

    private static void MoveAway(IntPtr window)
    {
        if ((GetWindowLong(window, GWL_STYLE) & WS_CHILD) != 0) return;
        SetWindowLong(window, GWL_EXSTYLE, GetWindowLong(window, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN) + 200;
        SetWindowPos(window, IntPtr.Zero, x, GetSystemMetrics(SM_YVIRTUALSCREEN), 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public IntPtr LParam, WParam; public int Id; public IntPtr Window; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Position { public IntPtr Window, After; public int X, Y, Width, Height; public uint Flags; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
