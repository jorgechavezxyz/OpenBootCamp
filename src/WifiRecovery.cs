using System;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using System.Security.AccessControl;
using System.Threading;

// Automatic Wi-Fi recovery (runs in the service as LocalSystem).
// The Broadcom Wi-Fi drivers in Boot Camp sometimes stop responding: the driver logs
// "Has determined that the network adapter is not functioning properly" (event 5002 from its own
// service, e.g. BCMPCIEDHD63) and Wi-Fi stays dead until the adapter is restarted. This watches the
// System log for errors from the Wi-Fi adapter's own driver, restarts the adapter, confirms it came
// back, and tells the signed-in app so it can show a notification. It only acts on a failure the
// driver itself reports, so it is safe on every Mac (and any Wi-Fi adapter).
internal sealed class WifiRecovery : IDisposable
{
    internal const string RecoveredName = @"Global\openbootcamp.WifiRecovered";
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "openbootcamp");
    internal static readonly string ResultPath = Path.Combine(Folder, "wifi-recovery.txt");
    private static readonly string OffPath = Path.Combine(Folder, "wifi-recovery-off");

    private EventLogWatcher watcher;
    private EventWaitHandle recovered;
    private readonly object gate = new object();
    private DateTime last = DateTime.MinValue;
    private int recentCount;
    private DateTime windowStart = DateTime.MinValue;
    private string service, pnpId;

    internal static bool Enabled
    {
        get { return !File.Exists(OffPath); }
        set
        {
            Directory.CreateDirectory(Folder);
            if (value) { if (File.Exists(OffPath)) File.Delete(OffPath); }
            else File.WriteAllText(OffPath, "Automatic Wi-Fi recovery is turned off.");
        }
    }

    // The service's running instance, for "Fix Wi-Fi now".
    internal static volatile WifiRecovery Current;

    internal static WifiRecovery Start()
    {
        var r = new WifiRecovery();
        Current = r;
        r.Begin();
        return r;
    }

    // Manual fallback from the app: restart the adapter now, even with automatic recovery off or
    // right after another restart. Runs in the background; the result reaches the app like an
    // automatic recovery. False: no Wi-Fi adapter, or a restart is already running.
    internal bool FixNow()
    {
        if (pnpId == null) CheckDevice();
        if (pnpId == null || stopping) return false;
        if (!Monitor.TryEnter(gate)) return false;
        Monitor.Exit(gate);
        ThreadPool.QueueUserWorkItem(_ => { try { Recover("requested from the app", true); } catch (Exception ex) { TouchBarLog.Write("Wi-Fi fix: " + ex.Message); } });
        return true;
    }

    private void Begin()
    {
        if (!FindAdapter(out service, out pnpId))
        {
            TouchBarLog.Write("Wi-Fi recovery: no Wi-Fi adapter found.");
            return;
        }
        var security = new EventWaitHandleSecurity();
        security.SetSecurityDescriptorSddlForm("D:(A;;GA;;;SY)(A;;0x100000;;;AU)");   // users may wait (unlabelled objects count as medium integrity)
        bool created;
        recovered = new EventWaitHandle(false, EventResetMode.AutoReset, RecoveredName, out created, security);

        // "Adapter not functioning" (5002) or critical events from the Wi-Fi driver; ordinary
        // error-level messages do not mean the adapter is stuck.
        string query = "*[System[Provider[@Name='" + service + "'] and (Level=1 or EventID=5002)]]";
        watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, query));
        watcher.EventRecordWritten += (sender, e) =>
        {
            // A broken subscription (event log service restarted, ...) also raises this, with no record:
            // that is not a Wi-Fi failure.
            if (e.EventRecord == null)
            {
                TouchBarLog.Write("Wi-Fi watcher: " + (e.EventException == null ? "no event" : e.EventException.Message));
                return;
            }
            string message = "";
            using (EventRecord record = e.EventRecord)
                try { message = record.FormatDescription() ?? ""; } catch (Exception) { }   // no message DLL: still a failure
            ThreadPool.QueueUserWorkItem(_ => RecoverSafe("driver reported: " + message.Trim()));
        };
        watcher.Enabled = true;
        TouchBarLog.Write("Wi-Fi recovery watching " + service + ".");
        // A failure from before the service started (or restarted) would otherwise go unnoticed.
        ThreadPool.QueueUserWorkItem(_ => CheckDevice());
    }

    // The driver failed after Wi-Fi last connected, and it still isn't connected: that failure was
    // missed (service not running, event lost, ...), so restart the adapter now.
    private void CheckMissedFailure()
    {
        try
        {
            if (Connected()) return;
            DateTime since = LastConnected(), day = DateTime.UtcNow.AddDays(-1);   // not an old failure on a Mac that now uses Ethernet
            if (!LastFailureBefore(since > day ? since : day))
                Recover("a failure since Wi-Fi last connected left it disconnected");
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi check: " + ex.Message); }
    }

    // Called after resume too: a Wi-Fi device left in an error state is restarted.
    internal void CheckDevice()
    {
        // The adapter wasn't there when the service started (early in boot, or already failed):
        // look for it again, so recovery isn't off for the whole boot.
        if (pnpId == null && watcher == null && !stopping)
        {
            lock (gate) if (pnpId == null && watcher == null)
                try { Begin(); } catch (Exception ex) { TouchBarLog.Write("Wi-Fi recovery start: " + ex.Message); return; }
            if (pnpId != null) TouchBarLog.Write("Wi-Fi recovery: adapter found after start.");
        }
        if (pnpId == null) return;
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPDeviceID = '" + pnpId.Replace("\\", "\\\\").Replace("'", "") + "'"))
                using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject d in c)
                    using (d)
                    {
                        int code = Convert.ToInt32(d["ConfigManagerErrorCode"]);
                        // 10 cannot start, 31 driver not working, 43 device reported a problem.
                        // Others (22 = disabled by the user, ...) are left alone.
                        if (code == 10 || code == 31 || code == 43)
                        {
                            Recover("device problem code " + code);
                            return;
                        }
                    }
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi check: " + ex.Message); }
        CheckMissedFailure();
    }

    private void Recover(string reason) { Recover(reason, false); }

    private void Recover(string reason, bool manual)
    {
        if (!Enabled && !manual) { TouchBarLog.Write("Wi-Fi failure (recovery off): " + reason); return; }
        if (stopping) return;
        if (!Monitor.TryEnter(gate))
        {
            // A restart is running: it checks for failures logged during it when it ends.
            return;
        }
        try
        {
            DateTime now = DateTime.UtcNow;
            // One failure often logs several events, so events right after a restart are not acted on
            // at once. But the adapter can really fail again that soon: look once more when the quiet
            // period ends (a new failure then gets its own restart).
            TimeSpan quiet = Quiet - (now - last);
            if (quiet > TimeSpan.Zero && !manual)
            {
                Recheck(quiet, "failed again shortly after a restart: " + reason);
                return;
            }
            if (now - windowStart > TimeSpan.FromHours(1)) { windowStart = now; recentCount = 0; }
            if (recentCount >= MaxPerHour && !manual)
            {
                // Don't loop, but don't give up for good either: look again when the hour is over.
                TouchBarLog.Write("Wi-Fi recovery paused: " + MaxPerHour + " restarts in the last hour.");
                Recheck(windowStart.AddHours(1) - now, "still failing after a pause: " + reason);
                return;
            }
            if (!manual) recentCount++;   // manual fixes never pause automatic recovery
            DateTime started = DateTime.UtcNow;
            TouchBarLog.Write("Wi-Fi failure, restarting the adapter (" + recentCount + " this hour): " + reason);
            Publish("busy", "Restarting the Wi-Fi adapter. This can take a minute or two.");
            bool ok = false;
            string detail;
            try
            {
                RestartAdapter();
                for (int i = 0; i < 30 && !ok && !stopping; i++)
                {
                    Thread.Sleep(1000);
                    ok = AdapterWorking();
                }
                // After repeated failures Windows stops trying to connect on its own: ask it to rejoin
                // the network it was last connected to.
                if (ok && !stopping && !WaitConnected(10)) Reconnect();
                detail = !ok ? "Wi-Fi was restarted but hasn't come back yet."
                    : Connected() ? "Wi-Fi was restarted and is connected again."
                    : "Wi-Fi was restarted and is on, but not connected to a network yet.";
            }
            catch (Exception ex) { detail = "Restarting Wi-Fi failed: " + ex.Message; }
            last = DateTime.UtcNow;
            TouchBarLog.Write("Wi-Fi recovery: " + detail);
            Publish(ok ? "ok" : "fail", detail);
            bool failedDuring = false;
            try { failedDuring = !LastFailureBefore(started.AddSeconds(5)); } catch (Exception) { }
            // Not back yet: try once more after the quiet period instead of leaving it broken.
            if (!ok) Recheck(Quiet, "did not come back after a restart");
            // The driver failed again while the restart ran (that event wasn't acted on): look again.
            else if (failedDuring) Recheck(Quiet, "the driver failed again during the restart");
            // On, but Windows wouldn't rejoin a network: that is still no Wi-Fi. Look again shortly
            // (ask Windows to reconnect first; restart once more only if that doesn't work).
            else if (!stopping && !ConnectedSafe()) Recheck(Quiet, "on but not connected to a network after a restart", true);
        }
        finally { Monitor.Exit(gate); }
    }

    private volatile bool stopping;

    // Looks at the adapter again after a delay and restarts it if it still isn't working.
    // Events within this long of a restart are treated as part of the same failure. It was 90 s, but
    // the driver can really fail again within a minute, and Wi-Fi stayed down for that whole wait.
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);

    // Restarts allowed per hour before recovery pauses until the hour is over (it was 4: a bad
    // Broadcom day can need more than that).
    private const int MaxPerHour = 15;

    private readonly object recheckLock = new object();
    private Timer recheckTimer;
    private DateTime recheckDue = DateTime.MaxValue;
    private string recheckReason;
    private bool recheckNeedNetwork;

    // One pending check: a sooner one replaces a later one (a check an hour away never hides one due
    // in 30 seconds).
    private void Recheck(TimeSpan delay, string reason, bool needNetwork = false)
    {
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        delay += TimeSpan.FromSeconds(2);
        DateTime due = DateTime.UtcNow + delay;
        lock (recheckLock)
        {
            if (stopping || due >= recheckDue) return;
            recheckDue = due;
            recheckReason = reason;
            recheckNeedNetwork = needNetwork;
            if (recheckTimer == null) recheckTimer = new Timer(_ => { try { RunRecheck(); } catch (Exception ex) { TouchBarLog.Write("Wi-Fi recheck: " + ex.Message); } }, null, Timeout.Infinite, Timeout.Infinite);
            recheckTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void RunRecheck()
    {
        string reason;
        bool needNetwork;
        lock (recheckLock)
        {
            reason = recheckReason;
            needNetwork = recheckNeedNetwork;
            recheckDue = DateTime.MaxValue;
        }
        {
            if (stopping) return;
            if (!AdapterWorkingSafe()) { Recover(reason); return; }
            if (!needNetwork) return;
            try
            {
                if (Connected()) return;
                Reconnect();
                if (Connected()) { TouchBarLog.Write("Wi-Fi recovery: reconnected without another restart."); Publish("ok", "Wi-Fi is connected again."); return; }
            }
            catch (Exception ex) { TouchBarLog.Write("Wi-Fi check: " + ex.Message); }
            Recover(reason);
        }
    }

    // Turns the adapter off and on. Windows' device calls can hang on a stuck driver, so each step
    // has a time limit, and pnputil's device restart is the fallback.
    private void RestartAdapter()
    {
        string wmiError = null;
        var abandoned = new int[1];
        try
        {
            bool done = System.Threading.Tasks.Task.Run(() =>
            {
                using (ManagementObject adapter = Adapter())
                {
                    if (adapter == null) throw new InvalidOperationException("The Wi-Fi adapter is missing.");
                    // Timed out and handed to pnputil: a late "off" here would undo its restart. (Once
                    // turned off, it is always turned back on below.)
                    if (Volatile.Read(ref abandoned[0]) != 0) return;
                    uint rc = Convert.ToUInt32(adapter.InvokeMethod("Disable", null));
                    if (rc != 0) throw new InvalidOperationException("Windows refused to turn the adapter off (code " + rc + ").");
                    Thread.Sleep(3000);
                    rc = Convert.ToUInt32(adapter.InvokeMethod("Enable", null));
                    if (rc != 0) throw new InvalidOperationException("Windows refused to turn the adapter back on (code " + rc + ").");
                }
            }).Wait(TimeSpan.FromSeconds(60));
            if (done) return;
            Volatile.Write(ref abandoned[0], 1);
            wmiError = "Windows didn't finish turning the adapter off and on within a minute";
        }
        catch (AggregateException ex) { wmiError = ex.InnerException != null ? ex.InnerException.Message : ex.Message; }
        TouchBarLog.Write("Wi-Fi recovery: " + wmiError + "; restarting the device with pnputil.");
        var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), "/restart-device \"" + pnpId + "\"")
        { UseShellExecute = false, CreateNoWindow = true };
        using (var p = System.Diagnostics.Process.Start(info))
        {
            if (!p.WaitForExit(90000)) throw new InvalidOperationException(wmiError + ", and the device restart didn't finish either.");
            if (p.ExitCode != 0 && p.ExitCode != 3010) throw new InvalidOperationException(wmiError + "; the device restart failed (" + p.ExitCode + ").");
        }
    }

    private bool AdapterWorkingSafe()
    {
        try { return AdapterWorking() && LastFailureBefore(last); } catch (Exception) { return false; }
    }

    // True if the driver has not reported "not functioning" since the given time.
    private bool LastFailureBefore(DateTime utc)
    {
        string query = "*[System[Provider[@Name='" + service + "'] and (Level=1 or EventID=5002) and TimeCreated[@SystemTime>='"
            + utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]";
        using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query)))
        using (EventRecord r = reader.ReadEvent())
            return r == null;
    }

    // Result file + event the app waits on to show its notification.
    private void Publish(string state, string detail)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(ResultPath, state + "\n" + detail);
            if (recovered != null && !stopping) recovered.Set();
        }
        catch (Exception) { }
    }

    private ManagementObject Adapter() { return Adapter("*"); }

    private ManagementObject Adapter(string fields)
    {
        using (var q = new ManagementObjectSearcher("SELECT " + fields + " FROM Win32_NetworkAdapter WHERE PNPDeviceID = '" + pnpId.Replace("\\", "\\\\").Replace("'", "") + "'"))
        using (ManagementObjectCollection c = q.Get())
            foreach (ManagementObject a in c) return a;
        return null;
    }

    // Polled about once a second during a recovery: read only the status.
    private int Status()
    {
        using (ManagementObject a = Adapter("NetConnectionStatus"))
            return a == null || a["NetConnectionStatus"] == null ? -1 : Convert.ToInt32(a["NetConnectionStatus"]);
    }

    private bool WaitConnected(int seconds)
    {
        for (int i = 0; i < seconds && !stopping; i++)
        {
            if (Connected()) return true;
            Thread.Sleep(1000);
        }
        return Connected();
    }

    private void Reconnect()
    {
        string profile = LastProfile();
        if (profile == null || profile.IndexOf('"') >= 0) return;
        // Name the interface too: with a second Wi-Fi adapter (a USB dongle) netsh needs it.
        string iface = null;
        try { using (ManagementObject a = Adapter("NetConnectionID")) if (a != null) iface = Convert.ToString(a["NetConnectionID"]); }
        catch (Exception) { }
        string args = "wlan connect name=\"" + profile + "\"" + (String.IsNullOrEmpty(iface) || iface.IndexOf('"') >= 0 ? "" : " interface=\"" + iface + "\"");
        TouchBarLog.Write("Wi-Fi recovery: asking Windows to reconnect to " + profile + ".");
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args)
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(info))
                if (p.WaitForExit(15000) && p.ExitCode != 0) TouchBarLog.Write("Wi-Fi reconnect: netsh exit " + p.ExitCode + ".");
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi reconnect: " + ex.Message); return; }
        WaitConnected(20);
    }

    // The Wi-Fi profile of the last successful connection (WLAN AutoConfig event 8001).
    private static string LastProfile()
    {
        try
        {
            var q = new EventLogQuery("Microsoft-Windows-WLAN-AutoConfig/Operational", PathType.LogName, "*[System[EventID=8001]]") { ReverseDirection = true };
            using (var reader = new EventLogReader(q))
            using (EventRecord r = reader.ReadEvent())
            {
                if (r == null) return null;
                var x = new System.Xml.XmlDocument();
                x.LoadXml(r.ToXml());
                foreach (System.Xml.XmlNode n in x.GetElementsByTagName("Data"))
                    if (n.Attributes != null && n.Attributes["Name"] != null && n.Attributes["Name"].Value == "ProfileName")
                        return n.InnerText.Length > 0 ? n.InnerText : null;
            }
        }
        catch (Exception) { }
        return null;
    }

    // When Wi-Fi last connected (WLAN AutoConfig event 8001), or 7 days ago if the log has none.
    private static DateTime LastConnected()
    {
        try
        {
            var q = new EventLogQuery("Microsoft-Windows-WLAN-AutoConfig/Operational", PathType.LogName, "*[System[EventID=8001]]") { ReverseDirection = true };
            using (var reader = new EventLogReader(q))
            using (EventRecord r = reader.ReadEvent())
                if (r != null && r.TimeCreated.HasValue) return r.TimeCreated.Value.ToUniversalTime();
        }
        catch (Exception) { }
        return DateTime.UtcNow.AddDays(-7);
    }

    private bool Connected() { return Status() == 2; }
    private bool ConnectedSafe() { try { return Connected(); } catch (Exception) { return false; } }

    // Thread-pool and timer entry points: an exception there would end the whole service.
    private void RecoverSafe(string reason)
    {
        try { Recover(reason); } catch (Exception ex) { TouchBarLog.Write("Wi-Fi recovery: " + ex.Message); }
    }

    private bool AdapterWorking()
    {
        int s = Status();   // 2 connected, 7 media disconnected (radio up, no network)
        return s == 2 || s == 7;
    }

    private static bool FindAdapter(out string service, out string pnp)
    {
        service = pnp = null;
        try
        {
            using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT PnPDeviceID FROM MSFT_NetAdapter WHERE NdisPhysicalMedium = 9 AND HardwareInterface = TRUE"))
                using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject a in c)
                    using (a) { pnp = Convert.ToString(a["PnPDeviceID"]); break; }
            if (String.IsNullOrEmpty(pnp)) return false;
            using (var q = new ManagementObjectSearcher("SELECT ServiceName FROM Win32_NetworkAdapter WHERE PNPDeviceID = '" + pnp.Replace("\\", "\\\\").Replace("'", "") + "'"))
                using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject a in c)
                    using (a) { service = Convert.ToString(a["ServiceName"]); break; }
            return !String.IsNullOrEmpty(service);
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi adapter lookup: " + ex.Message); return false; }
    }

    public void Dispose()
    {
        stopping = true;
        lock (recheckLock) if (recheckTimer != null) { recheckTimer.Dispose(); recheckTimer = null; }
        if (watcher != null) watcher.Enabled = false;
        if (!Monitor.TryEnter(gate, 10000)) return;   // let a running restart finish first
        Monitor.Exit(gate);
        if (watcher != null) { watcher.Enabled = false; watcher.Dispose(); watcher = null; }
        if (recovered != null) { recovered.Dispose(); recovered = null; }
    }
}
