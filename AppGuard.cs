using System;
using System.Diagnostics;
using System.Windows.Forms;

// While openbootcamp runs, Macs Fan Control must not: both drive the same SMC fan keys and its
// fan control would fight openbootcamp's. Its driver (used for the charge limit) is unaffected.
internal sealed partial class ControlPanel
{
    private Timer appGuard;
    private static readonly int OwnSession = System.Diagnostics.Process.GetCurrentProcess().SessionId;

    private void StartAppGuard()
    {
        if (preview) return;
        appGuard = new Timer { Interval = 1500 };
        appGuard.Tick += delegate { CloseConflictingApps(false); };
        appGuard.Start();
        CloseConflictingApps(true);   // Macs Fan Control already open when openbootcamp starts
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
    }
}
