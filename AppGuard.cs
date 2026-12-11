using System;
using System.Diagnostics;
using System.Windows.Forms;

// While openbootcamp runs, Macs Fan Control must not: both drive the same SMC fan keys and its
// fan control would fight openbootcamp's. Its driver (used for the charge limit) is unaffected.
internal sealed partial class ControlPanel
{
    private Timer appGuard;

    private void StartAppGuard()
    {
        if (preview) return;
        appGuard = new Timer { Interval = 1500 };
        appGuard.Tick += delegate { CloseConflictingApps(); };
        appGuard.Start();
        CloseConflictingApps();
    }

    private void CloseConflictingApps()
    {
        int session = Process.GetCurrentProcess().SessionId;
        bool closed = false;
        foreach (Process p in Process.GetProcessesByName("MacsFanControl"))
        {
            using (p)
            {
                if (p.SessionId != session) continue;
                try { p.Kill(); closed = true; }
                catch (Exception) { }   // e.g. started elevated: can't be closed from here
            }
        }
        if (closed && trayIcon != null)
            trayIcon.ShowBalloonTip(8000, "Macs Fan Control was closed",
                "It controls the same fans as openbootcamp and would interfere with it. Quit openbootcamp first to use Macs Fan Control.",
                ToolTipIcon.Warning);
    }

    private void StopAppGuard()
    {
        if (appGuard != null) { appGuard.Dispose(); appGuard = null; }
    }
}
