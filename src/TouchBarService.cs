using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;
using System.Security.AccessControl;
using System.Security.Principal;
using System.IO;

// Windows service "T2TouchBar": drives the Touch Bar from boot (lock screen, sign-in screen) with
// the default layout, and steps aside while a signed-in openbootcamp owns the Touch Bar.
// A user openbootcamp holds the Global\T2Control.TouchBarUser mutex while its Touch Bar host runs.
internal sealed class TouchBarService : ServiceBase
{
    internal const string Name = "T2TouchBar";
    internal const string UserMutex = @"Global\T2Control.TouchBarUser";
    private const string WantedName = @"Global\openbootcamp.TouchBarWanted", ReleasedName = @"Global\openbootcamp.TouchBarReleased";
    private EventWaitHandle wanted, released;

    // Signed-in user: wait (briefly) until the service has stopped drawing. Returns at once when
    // the service isn't running or isn't showing the bar.
    internal static void WaitForRelease(int timeoutMs)
    {
        EventWaitHandle want, done;
        if (!EventWaitHandle.TryOpenExisting(WantedName, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, out want)) return;
        using (want)
        {
            if (!EventWaitHandle.TryOpenExisting(ReleasedName, EventWaitHandleRights.Synchronize, out done)) return;
            using (done)
            {
                want.Set();
                if (!done.WaitOne(timeoutMs)) TouchBarLog.Write("Touch Bar service did not confirm the handover in time.");
            }
        }
    }

    private static EventWaitHandle GlobalEvent(string name, bool manual)
    {
        // SYSTEM full access; signed-in users may signal and wait (medium integrity label).
        var security = new EventWaitHandleSecurity();
        security.SetSecurityDescriptorSddlForm("D:(A;;GA;;;SY)(A;;0x100002;;;AU)");
        bool created;
        return new EventWaitHandle(false, manual ? EventResetMode.ManualReset : EventResetMode.AutoReset, name, out created, security);
    }
    private Thread worker;
    private readonly ManualResetEvent stop = new ManualResetEvent(false);

    internal TouchBarService() { ServiceName = Name; CanHandlePowerEvent = true; CanHandleSessionChangeEvent = true; }

    // ThrottleStop add-on: start it as soon as someone signs in.
    protected override void OnSessionChange(SessionChangeDescription change)
    {
        if (change.Reason == SessionChangeReason.SessionLogon)
            ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(5000)) { ThrottleStopAddon.Keep(false); ScheduleGuard(); } });
    }

    // ── ThrottleStop guard: it may change BD PROCHOT and nothing else ──
    private void CaptureCpuBaseline()
    {
        PowerLimitsService p = powerLimits;
        if (p == null || !ThrottleStopAddon.Installed) return;
        bool other;
        if (ThrottleStopAddon.Running(out other) || other) return;   // only a clean baseline
        try { p.CaptureBaseline(); } catch (Exception ex) { TouchBarLog.Write("ThrottleStop guard: " + ex.Message); }
    }

    private void GuardThrottleStop()
    {
        PowerLimitsService p = powerLimits;
        if (p == null || !ThrottleStopAddon.Installed || ThrottleStopAddon.Blocked) return;
        bool other;
        bool ours = ThrottleStopAddon.Running(out other);
        if (!p.HasBaseline) { if (!ours && !other) CaptureCpuBaseline(); return; }
        if (!ours) return;   // only ours is held to this; a user's own copy is theirs
        List<string> changed;
        try { changed = p.CheckBaseline(false); } catch (Exception ex) { TouchBarLog.Write("ThrottleStop guard: " + ex.Message); return; }
        if (changed.Count == 0) return;
        ThrottleStopAddon.Block();   // stop it first, or it writes the registers again
        try { changed = p.CheckBaseline(true); } catch (Exception) { }
        TouchBarLog.Write("ThrottleStop guard: ThrottleStop changed CPU settings other than BD PROCHOT (" + string.Join("; ", changed.ToArray()) + "). Stopped it until Windows restarts.");
    }

    // A check shortly after each start, as well as every 5 minutes.
    private void ScheduleGuard()
    {
        ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(30000)) GuardThrottleStop(); });
    }

    private long lastResume = Environment.TickCount - 60000;

    protected override void OnStart(string[] args)
    {
        worker = new Thread(Run) { IsBackground = true, Name = "Touch Bar service" };
        worker.Start();
    }

    protected override void OnStop()
    {
        stop.Set();
        // Teardown (Wi-Fi watcher, Touch Bar host, drivers) can take longer than the default wait.
        RequestAdditionalTime(20000);
        if (worker != null && !worker.Join(18000)) TouchBarLog.Write("Service: shutdown timed out.");
    }

    private TouchBarHost host;
    private int repairing;
    private PowerLimitsService powerLimits;
    private readonly object hostLock = new object();
    private WifiRecovery wifi;

    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (status == PowerBroadcastStatus.ResumeSuspend || status == PowerBroadcastStatus.ResumeAutomatic)
        {
            // Windows sends both on a wake with a user present: do the work once.
            long now = Environment.TickCount;
            if (now - Interlocked.Exchange(ref lastResume, now) < 10000) return true;
            // Off the service control thread: the loop can hold hostLock for seconds.
            ThreadPool.QueueUserWorkItem(delegate { lock (hostLock) if (host != null) host.Reconnect(); });   // never a host the loop is disposing
            PowerLimitsService p = powerLimits;
            if (p != null)
                ThreadPool.QueueUserWorkItem(delegate
                {
                    // Firmware can rewrite the limits a little after wake: apply now and twice more.
                    foreach (int wait in new[] { 0, 5000, 30000 })
                    {
                        if (stop.WaitOne(wait)) return;
                        try { p.Reapply(); } catch (Exception ex) { TouchBarLog.Write("Resume reapply: " + ex.Message); }
                    }
                });
            ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(10000)) RestoreAbandonedFans(); });
            // ThrottleStop add-on: restart it so BD PROCHOT is applied again after sleep.
            ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(3000)) { ThrottleStopAddon.Keep(true); ScheduleGuard(); } });
            WifiRecovery w = wifi;
            if (w != null) ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(15000)) try { w.CheckDevice(); } catch (Exception ex) { TouchBarLog.Write("Wi-Fi check: " + ex.Message); } });
        }
        return true;
    }

    // Fans the app left in manual mode when it (or the Mac) went down mid-run.
    private static void RestoreAbandonedFans()
    {
        try
        {
            string done = CoolingHardware.RestoreAbandonedFans();
            if (done != null) TouchBarLog.Write(done);
        }
        catch (Exception ex) { TouchBarLog.Write("Fan check: " + ex.Message); }
    }

    // ProgramData\openbootcamp holds files this service (SYSTEM) writes and acts on (power limits,
    // charge limit, Wi-Fi state). ProgramData lets every user create files in a new folder, which
    // would let a standard user plant or link files there: allow only SYSTEM and Administrators to
    // write, users to read. Files a user already created there are removed.
    internal static void SecureDataFolder()
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "openbootcamp");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) { TouchBarLog.Write("Data folder is a link; not securing it."); return; }
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            acl.SetOwner(admins);
            Directory.SetAccessControl(folder, acl);
            // Anything inside not owned by SYSTEM/Administrators was put there by a user: remove it
            // (the service and the installer recreate what they need).
            foreach (string entry in Directory.GetFileSystemEntries(folder, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    bool link = (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0;
                    var owner = (SecurityIdentifier)File.GetAccessControl(entry).GetOwner(typeof(SecurityIdentifier));
                    if (link || (owner != system && owner != admins))
                    {
                        TouchBarLog.Write("Removing a file not created by openbootcamp from its data folder: " + Path.GetFileName(entry));
                        if (Directory.Exists(entry) && !link) Directory.Delete(entry, true);
                        else if (Directory.Exists(entry)) Directory.Delete(entry);
                        else File.Delete(entry);
                    }
                }
                catch (Exception ex) { TouchBarLog.Write("Data folder check: " + ex.Message); }
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Could not secure the data folder: " + ex.Message); }
    }

    private void Run()
    {
        TouchBarLog.Write("Service started.");
        SecureDataFolder();
        ThreadPool.QueueUserWorkItem(delegate { if (!stop.WaitOne(20000)) RestoreAbandonedFans(); });
        // Start the Macs Fan Control SMC driver (demand-start) so fans and charge limit work without admin.
        try { using (var smc = new ServiceController("AppleSMC")) if (smc.Status == ServiceControllerStatus.Stopped) smc.Start(); }
        catch (Exception) { }
        try { powerLimits = PowerLimitsService.Start(); }
        catch (Exception ex) { TouchBarLog.Write("Power limits unavailable: " + ex.Message); }
        CaptureCpuBaseline();
        try { wifi = WifiRecovery.Start(); }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi recovery unavailable: " + ex.Message); }
        try { wanted = GlobalEvent(WantedName, false); released = GlobalEvent(ReleasedName, true); released.Set(); }
        catch (Exception ex) { TouchBarLog.Write("Handover events unavailable: " + ex.Message); }
        var waits = wanted != null ? new WaitHandle[] { stop, wanted } : new WaitHandle[] { stop };
        int retry = 1000;            // grows while there is no Touch Bar to show (none, or Apple's driver)
        DateTime nextStart = DateTime.MinValue, nextDriverCheck = DateTime.MinValue;
        while (WaitHandle.WaitAny(waits, 1000) != 0)
        {
            if (DateTime.UtcNow >= nextDriverCheck)
            {
                nextDriverCheck = DateTime.UtcNow.AddMinutes(5);
                // A repair restarts the device and can take 20 s: keep the handover loop responsive.
                if (Interlocked.CompareExchange(ref repairing, 1, 0) == 0)
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            try { TouchBarInboxSetup.RepairIfReverted(); }
                            catch (Exception ex) { TouchBarLog.Write("Touch Bar driver check: " + ex.Message); }
                            // Also starts the ThrottleStop add-on at boot, and again if it ever stops,
                            // and checks it changed nothing but BD PROCHOT.
                            GuardThrottleStop();
                            ThrottleStopAddon.Keep(false);
                            ScheduleGuard();
                            // And catches a Wi-Fi device left in an error state that no event reported.
                            WifiRecovery w = wifi;
                            if (w != null) w.CheckDevice();
                            // Speaker tuning dropped by a Windows or audio driver update: attach it again.
                            try { SpeakerSetup.Repair(); }
                            catch (Exception ex) { TouchBarLog.Write("Speaker tuning check: " + ex.Message); }
                        }
                        catch (Exception ex) { TouchBarLog.Write("Service check: " + ex.Message); }
                        finally { Interlocked.Exchange(ref repairing, 0); }   // a slow check never overlaps the next
                    });
            }
            try
            {
                bool userActive = UserOwnsTouchBar();
                lock (hostLock)
                {
                    if (userActive)
                    {
                        if (host != null)
                        {
                            TouchBarLog.Write("Service: signed-in openbootcamp took the Touch Bar.");
                            host.Dispose();
                            host = null;
                        }
                        if (released != null) released.Set();   // port is free: the user app may connect
                        retry = 1000;
                        nextStart = DateTime.MinValue;
                    }
                    else if (host == null && DateTime.UtcNow >= nextStart)
                    {
                        if (released != null) released.Reset();
                        if (UserOwnsTouchBar()) { if (released != null) released.Set(); continue; }   // the app arrived meanwhile
                        host = TouchBarHost.Start(TouchBarLayout.Default());
                        if (host != null) { TouchBarLog.Write("Service: showing the default layout."); retry = 1000; }
                        else
                        {
                            if (released != null) released.Set();
                            if (retry == 1000) TouchBarLog.Write("Service: no Touch Bar to show; retrying less often.");
                            nextStart = DateTime.UtcNow.AddMilliseconds(retry);
                            retry = Math.Min(retry * 2, 60000);
                        }
                    }
                }
            }
            catch (Exception ex) { TouchBarLog.Write("Service loop: " + ex.Message); }   // never take the power pipe down with it
        }
        lock (hostLock)
        {
            if (host != null) host.Dispose();
            host = null;
        }
        if (released != null) { released.Set(); released.Dispose(); }
        if (wanted != null) wanted.Dispose();
        if (powerLimits != null) powerLimits.Dispose();
        if (wifi != null) wifi.Dispose();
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
        try
        {
            using (var old = new System.ServiceProcess.ServiceController(Name))
                if (old.Status != System.ServiceProcess.ServiceControllerStatus.Stopped)
                {
                    old.Stop();
                    old.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                }
        }
        catch (Exception) { }   // not installed, or already stopping
        Sc("delete " + Name);
        // Deletion completes once every handle to the service is closed.
        for (int i = 0; i < 60; i++)
        {
            bool gone;
            try { using (var s = new System.ServiceProcess.ServiceController(Name)) { var unused = s.Status; gone = false; } }
            catch (InvalidOperationException) { gone = true; }
            if (gone) break;
            Thread.Sleep(250);
        }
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
