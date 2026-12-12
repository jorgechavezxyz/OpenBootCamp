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
        foreach (Process p in Process.GetProcessesByName("MacsFanControl"))
        {
            using (p)
            {
                if (p.SessionId != OwnSession) continue;
                try { p.Kill(); closed = true; }
                catch (Exception) { }   // e.g. started elevated: can't be closed from here
            }
        }
        if (closed && trayIcon != null)
            trayIcon.ShowBalloonTip(8000, "Macs Fan Control was closed",
                (atStartup ? "openbootcamp closed it when starting. " : "") + "It controls the same fans as openbootcamp and would interfere with it. Quit openbootcamp first to use Macs Fan Control.",
                ToolTipIcon.Warning);
    }

    private void StopAppGuard()
    {
        if (appGuard != null) { appGuard.Dispose(); appGuard = null; }
        if (guardHook != IntPtr.Zero) { UnhookWinEvent(guardHook); guardHook = IntPtr.Zero; }
    }

}
