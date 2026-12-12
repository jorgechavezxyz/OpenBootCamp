using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// While openbootcamp runs, Macs Fan Control must not: both drive the same SMC fan keys and its
// fan control would fight openbootcamp's. Its driver (used for fans and the charge limit) is unaffected.
// Checked when any window comes to the front (instant, no polling) plus a slow backup sweep for
// copies that start hidden in the tray.
internal sealed partial class ControlPanel
{
    private Timer appGuard;
    private static readonly int OwnSession = Process.GetCurrentProcess().SessionId;
    private IntPtr guardHook;
    private WinEventProc guardProc;

    private void StartAppGuard()
    {
        if (preview) return;
        appGuard = new Timer { Interval = 15000 };
        appGuard.Tick += delegate { CloseConflictingApps(false); };
        appGuard.Start();
        guardProc = GuardForeground;
        guardHook = SetWinEventHook(3 /* EVENT_SYSTEM_FOREGROUND */, 3, IntPtr.Zero, guardProc, 0, 0, 0 /* out of context */);
        CloseConflictingApps(true);   // Macs Fan Control already open when openbootcamp starts
        ListenForWifiRecovery();
        CheckForUpdatesQuietly();
    }

    private void GuardForeground(IntPtr hook, uint e, IntPtr window, int obj, int child, uint thread, uint time)
    {
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        try
        {
            using (Process p = Process.GetProcessById((int)pid))
                if (String.Equals(p.ProcessName, "MacsFanControl", StringComparison.OrdinalIgnoreCase))
                    CloseConflictingApps(false);
        }
        catch (Exception) { }
    }

    private void CloseConflictingApps(bool atStartup)
    {
        bool closed = false;
        closed = KillAll("MacsFanControl");
        if (BlockBootCamp && KillAll("Bootcamp") && !atStartup && trayIcon != null)   // quiet at sign-in, where it always starts
            trayIcon.ShowBalloonTip(6000, "Boot Camp was closed",
                "openbootcamp replaces Apple's Boot Camp tray app. To use it again, turn off \"Close Apple's Boot Camp tray app\" in Settings. Its keyboard and trackpad options are under Settings > Boot Camp Control Panel.", ToolTipIcon.Info);
        if (closed && trayIcon != null)
            trayIcon.ShowBalloonTip(8000, "Macs Fan Control was closed",
                (atStartup ? "openbootcamp closed it when starting. " : "") + "It controls the same fans as openbootcamp and would interfere with it. Quit openbootcamp first to use Macs Fan Control.",
                ToolTipIcon.Warning);
    }

    private static bool KillAll(string name)
    {
        bool any = false;
        foreach (Process p in Process.GetProcessesByName(name))
            using (p)
            {
                if (p.SessionId != OwnSession) continue;
                try { p.Kill(); any = true; }
                catch (Exception) { }   // e.g. started elevated: can't be closed from here
            }
        return any;
    }

    // Apple's Boot Camp tray app (Bootcamp.exe) isn't needed by openbootcamp; blocked unless the user turns this off.
    internal static bool BlockBootCamp
    {
        get
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\openbootcamp"))
                return k == null || !0.Equals(k.GetValue("BlockBootCamp"));
        }
        set
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\openbootcamp"))
                k.SetValue("BlockBootCamp", value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        }
    }

    private void StopAppGuard()
    {
        if (appGuard != null) { appGuard.Dispose(); appGuard = null; }
        if (guardHook != IntPtr.Zero) { UnhookWinEvent(guardHook); guardHook = IntPtr.Zero; }
    }

}
