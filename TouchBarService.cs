using System;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;

// Windows service "T2TouchBar": drives the Touch Bar from boot (lock screen, sign-in screen) with
// the default layout, and steps aside while a signed-in openbootcamp owns the Touch Bar.
// A user openbootcamp holds the Global\T2Control.TouchBarUser mutex while its Touch Bar host runs.
internal sealed class TouchBarService : ServiceBase
{
    internal const string Name = "T2TouchBar";
    internal const string UserMutex = @"Global\T2Control.TouchBarUser";
    private Thread worker;
    private readonly ManualResetEvent stop = new ManualResetEvent(false);

    internal TouchBarService() { ServiceName = Name; CanHandlePowerEvent = true; }

    protected override void OnStart(string[] args)
    {
        worker = new Thread(Run) { IsBackground = true, Name = "Touch Bar service" };
        worker.Start();
    }

    protected override void OnStop()
    {
        stop.Set();
        if (worker != null) worker.Join(5000);
    }

    private TouchBarHost host;
    private PowerLimitsService powerLimits;

    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (status == PowerBroadcastStatus.ResumeSuspend || status == PowerBroadcastStatus.ResumeAutomatic)
        {
            TouchBarHost h = host;
            if (h != null) h.Reconnect();
            PowerLimitsService p = powerLimits;
            if (p != null) ThreadPool.QueueUserWorkItem(delegate { p.Reapply(); });
        }
        return true;
    }

    private void Run()
    {
        TouchBarLog.Write("Service started.");
        try { powerLimits = PowerLimitsService.Start(); }
        catch (Exception ex) { TouchBarLog.Write("Power limits unavailable: " + ex.Message); }
        while (!stop.WaitOne(250))
        {
            try
            {
            bool userActive = UserOwnsTouchBar();
            if (userActive && host != null)
            {
                TouchBarLog.Write("Service: signed-in openbootcamp took the Touch Bar.");
                host.Dispose();
                host = null;
            }
            else if (!userActive && host == null)
            {
                TouchBarLog.Write("Service: showing the default layout.");
                host = TouchBarHost.Start(TouchBarLayout.Default());
            }
            }
            catch (Exception ex) { TouchBarLog.Write("Service loop: " + ex.Message); }   // never take the power pipe down with it
        }
        if (host != null) host.Dispose();
        host = null;
        if (powerLimits != null) powerLimits.Dispose();
    }

    private static bool UserOwnsTouchBar()
    {
        Mutex m;
        if (!Mutex.TryOpenExisting(UserMutex, System.Security.AccessControl.MutexRights.Synchronize, out m)) return false;
        m.Dispose();
        return true;
    }

    // Elevated: install (or update) and start the service; uninstall on restore.
    internal static string Install()
    {
        string exe = System.Windows.Forms.Application.ExecutablePath;
        Sc("stop " + Name);
        Sc("delete " + Name);
        Thread.Sleep(500);
        string r = Sc("create " + Name + " binPath= \"\\\"" + exe + "\\\" --touch-bar-service\" start= auto DisplayName= \"openbootcamp Touch Bar\"");
        Sc("description " + Name + " \"Shows the Touch Bar before sign-in and on the lock screen, using Windows' built-in drivers.\"");
        Sc("failure " + Name + " reset= 86400 actions= restart/5000/restart/5000/restart/30000");
        return r + Sc("start " + Name);
    }

    internal static string Remove()
    {
        return Sc("stop " + Name) + Sc("delete " + Name);
    }

    private static string Sc(string arguments)
    {
        using (Process p = Process.Start(new ProcessStartInfo(Environment.SystemDirectory + @"\sc.exe", arguments)
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }))
        {
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return "sc " + arguments.Split(' ')[0] + ": " + p.ExitCode + Environment.NewLine;
        }
    }
}
