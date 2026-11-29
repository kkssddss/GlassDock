using System.Diagnostics;
using System.Runtime.InteropServices;
using GlassDock.Core;
using GlassDock.Shell;

namespace GlassDock.Apps;

/// <summary>
/// Lock, sleep, sign out, restart and shut down, as on the Start menu's power button. Restart and shut
/// down go through Windows' own shutdown.exe, so apps with unsaved work can still ask to wait.
/// </summary>
public static partial class Power
{
    /// <summary>The power menu's items, in the Start menu's order.</summary>
    public static List<(string?, Action?)> Menu() =>
    [
        (Strings.PowerLock, Lock),
        (Strings.PowerSleep, Sleep),
        (Strings.PowerSignOut, SignOut),
        (null, null),
        (Strings.PowerRestart, () => Shutdown("/r /t 0")),
        (Strings.PowerShutDown, () => Shutdown("/s /t 0")),
    ];

    static void Lock()
    {
        if (!LockWorkStation()) Log.Write("lock: " + Marshal.GetLastPInvokeError());
    }

    static void Sleep()
    {
        if (!SetSuspendState(false, false, false)) Log.Write("sleep: " + Marshal.GetLastPInvokeError());
    }

    static void SignOut()
    {
        if (!ExitWindowsEx(0 /* EWX_LOGOFF */, 0)) Log.Write("sign out: " + Marshal.GetLastPInvokeError());
    }

    static void Shutdown(string args)
    {
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception e) { Log.Write($"shutdown {args}: {e.Message}"); }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool wakeupEventsDisabled);
}
