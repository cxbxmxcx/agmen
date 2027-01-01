using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Agmen.Services;

namespace Agmen.Hosting;

/// <summary>
/// Lets a terminal go without ending the workspace. Screen readers, writing assistants and Agmen's
/// own <see cref="TerminalText"/> read a terminal through UI Automation, which keeps the provider
/// the terminal handed it. Windows Terminal's control (1.25) frees a terminal without telling UI
/// Automation, so the next read of that provider crashes the process, with every session in it.
/// The control doesn't give its provider to anyone else, so Agmen stands between the control and the
/// Windows function that hands it out, and disconnects the provider before its terminal goes.
/// </summary>
internal static class TerminalProviders
{
    private const string Library = "Microsoft.Terminal.Control.dll";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr HandOut(IntPtr window, IntPtr wParam, IntPtr lParam, IntPtr provider);

    /// <summary>What each terminal's window handed out, or zero once it's closing. Windows ask on the UI thread, so only that thread uses it.</summary>
    private static readonly Dictionary<IntPtr, IntPtr> Given = [];
    private static readonly HandOut Note = OnHandOut;   // the control calls it as long as Agmen runs
    private static HandOut? _handOut;

    /// <summary>Start noting what terminals hand out. Call it before the first one is created.</summary>
    internal static void Watch()
    {
        if (_handOut is not null) return;
        try
        {
            var library = NativeLibrary.Load(Library, typeof(Microsoft.Terminal.Wpf.TerminalControl).Assembly, null);
            var slot = ImportSlot(library, "UiaReturnRawElementProvider");
            _handOut = Marshal.GetDelegateForFunctionPointer<HandOut>(Marshal.ReadIntPtr(slot));
            if (!VirtualProtect(slot, IntPtr.Size, PAGE_READWRITE, out var protection)) throw new Win32Exception();
            Marshal.WriteIntPtr(slot, Marshal.GetFunctionPointerForDelegate(Note));
            VirtualProtect(slot, IntPtr.Size, protection, out _);
        }
        catch (Exception ex)
        {
            _handOut ??= (_, _, _, _) => IntPtr.Zero;   // don't try again for every terminal
            Log.Write($"terminal: can't follow its UI Automation provider, so a program that reads a closing terminal can crash Agmen: {ex.Message}");
        }
    }

    /// <summary>Cut off whoever reads this terminal. They get an error from here on, and the window answers nobody new.</summary>
    internal static void Disconnect(IntPtr window)
    {
        Given.Remove(window, out var provider);
        Given[window] = IntPtr.Zero;
        if (provider == IntPtr.Zero) return;
        int result = UiaDisconnectProvider(provider);
        if (result != 0) Log.Write($"terminal: couldn't disconnect its UI Automation provider: 0x{result:X8}");
        Marshal.Release(provider);
    }

    /// <summary>Destroy a terminal that nothing writes to any more.</summary>
    internal static void Destroy(HwndHost terminal)
    {
        var window = terminal.Handle;
        Disconnect(window);
        terminal.Dispose();
        Given.Remove(window);   // Windows may give the same handle to another window
    }

    private static IntPtr OnHandOut(IntPtr window, IntPtr wParam, IntPtr lParam, IntPtr provider)
    {
        if (!Given.TryGetValue(window, out var given))
        {
            if (provider != IntPtr.Zero) Marshal.AddRef(provider);
            Given[window] = given = provider;
        }
        return given == IntPtr.Zero ? IntPtr.Zero : _handOut!(window, wParam, lParam, provider);
    }

    /// <summary>Where a loaded library keeps the address of a function it imports by name.</summary>
    private static IntPtr ImportSlot(IntPtr library, string function)
    {
        // The second directory in the optional header lists the imports, in 20 bytes for each library.
        var header = library + Marshal.ReadInt32(library, 0x3C);
        for (var import = library + Marshal.ReadInt32(header, 24 + 112 + 8); Marshal.ReadInt32(import, 12) != 0; import += 20)
        {
            var names = library + Marshal.ReadInt32(import);
            var addresses = library + Marshal.ReadInt32(import, 16);
            for (int at = 0; Marshal.ReadInt64(names, at) is var name and not 0; at += 8)
                if (name > 0 && Marshal.PtrToStringAnsi(library + (int)name + 2) == function) return addresses + at;   // below zero: a number, not a name
        }
        throw new EntryPointNotFoundException($"{Library} doesn't import {function}.");
    }

    private const uint PAGE_READWRITE = 0x04;

    [DllImport("UIAutomationCore.dll")] private static extern int UiaDisconnectProvider(IntPtr provider);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualProtect(IntPtr address, nint size, uint protection, out uint previous);
}
