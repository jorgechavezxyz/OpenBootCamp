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
            if (!Present()) { Recover("the Wi-Fi adapter disappeared from the system"); return; }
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
        // The card already fell off the bus and couldn't be found again: only a full shutdown brings
        // it back, so don't keep restarting its port. A manual fix still tries.
        if (gone && !manual)
        {
            if (!Present()) return;
            gone = false;
        }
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
                // The card can drop off the PCI bus entirely (Windows 11 + Broadcom on T2 Macs):
                // there is then nothing to turn off and on, so look for it on the bus again.
                if (!Present()) BringBack();
                else RestartAdapter();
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
            if (!ok && !Present()) { gone = true; return; }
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
    private volatile bool gone;   // fell off the bus and a rescan didn't find it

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
        // The profile name comes from a network's name (anyone nearby picks it): only pass names that
        // can't end the quoted argument (a quote, or a trailing backslash that escapes the quote) or
        // carry control characters.
        if (profile == null || profile.IndexOf('"') >= 0 || profile.EndsWith("\\") || profile.Length > 256) return;
        foreach (char ch in profile) if (Char.IsControl(ch)) return;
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

    private static readonly string AdapterPath = Path.Combine(Folder, "wifi-adapter.txt");

    private static bool FindAdapter(out string service, out string pnp)
    {
        service = pnp = null;
        try
        {
            using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT PnPDeviceID FROM MSFT_NetAdapter WHERE NdisPhysicalMedium = 9 AND HardwareInterface = TRUE"))
                using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject a in c)
                    using (a) { pnp = Convert.ToString(a["PnPDeviceID"]); break; }
            if (!String.IsNullOrEmpty(pnp))
            {
                using (var q = new ManagementObjectSearcher("SELECT ServiceName FROM Win32_NetworkAdapter WHERE PNPDeviceID = '" + pnp.Replace("\\", "\\\\").Replace("'", "") + "'"))
                    using (ManagementObjectCollection c = q.Get())
                    foreach (ManagementObject a in c)
                        using (a) { service = Convert.ToString(a["ServiceName"]); break; }
                if (!String.IsNullOrEmpty(service))
                {
                    try { Directory.CreateDirectory(Folder); File.WriteAllText(AdapterPath, pnp + "\n" + service); } catch (Exception) { }
                    return true;
                }
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi adapter lookup: " + ex.Message); }
        // Not present: the card may have dropped off the bus before the service started. Use the
        // adapter seen last time, or a Broadcom Wi-Fi device Windows has installed before.
        return FindMissingAdapter(out service, out pnp);
    }

    private static bool FindMissingAdapter(out string service, out string pnp)
    {
        service = pnp = null;
        try
        {
            // Users can create files in ProgramData\openbootcamp, and this id goes to pnputil as
            // SYSTEM: only trust it if it looks like a device id and Windows really has that network
            // device (and take the service from Windows, not from the file).
            if (File.Exists(AdapterPath))
            {
                string[] s = File.ReadAllText(AdapterPath).Split('\n');
                string svc;
                if (s.Length >= 1 && IsKnownNetDevice(s[0].Trim(), out svc)) { pnp = s[0].Trim(); service = svc; return true; }
            }
            using (var pci = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI"))
                if (pci != null)
                    foreach (string dev in pci.GetSubKeyNames())
                        if (dev.StartsWith("VEN_14E4", StringComparison.OrdinalIgnoreCase))
                            using (var d = pci.OpenSubKey(dev))
                                foreach (string inst in d.GetSubKeyNames())
                                    using (var k = d.OpenSubKey(inst))
                                    {
                                        string svc = Convert.ToString(k.GetValue("Service"));
                                        if (String.Equals(Convert.ToString(k.GetValue("ClassGUID")), "{4d36e972-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase)
                                            && svc.StartsWith("BCM", StringComparison.OrdinalIgnoreCase))
                                        { pnp = @"PCI\" + dev + @"\" + inst; service = svc; return true; }
                                    }
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi missing adapter lookup: " + ex.Message); }
        return false;
    }

    // A PCI network device id Windows has installed (HKLM, admin-only), with its driver service.
    internal static bool IsKnownNetDevice(string id, out string service)
    {
        service = null;
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}[0-9A-Z&_]*\\[0-9A-Z&_.]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return false;
        try
        {
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id))
            {
                if (k == null || !String.Equals(Convert.ToString(k.GetValue("ClassGUID")), "{4d36e972-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase))
                    return false;
                service = Convert.ToString(k.GetValue("Service"));
                return service.Length > 0;
            }
        }
        catch (Exception) { return false; }
    }

    // True if the Wi-Fi device is on the system now (not just remembered by Windows).
    private bool Present()
    {
        uint dn;
        return CM_Locate_DevNodeW(out dn, pnpId, 0) == 0;
    }

    // The card is gone from the bus: ask Windows to look for hardware again, then restart the PCIe
    // port it sits on (that retrains the link) and look again.
    private void BringBack()
    {
        TouchBarLog.Write("Wi-Fi recovery: the adapter is missing; scanning for it.");
        Pnputil("/scan-devices");
        if (WaitPresent(10)) return;
        string parent = Parent();
        if (parent != null && parent.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
        {
            TouchBarLog.Write("Wi-Fi recovery: restarting its PCIe port " + parent + ".");
            Pnputil("/restart-device \"" + parent + "\"");
            Pnputil("/scan-devices");
            if (WaitPresent(20)) return;
        }
        throw new InvalidOperationException("The Wi-Fi card dropped off the system and Windows can't find it again. Shut the Mac down fully (not Restart) and turn it back on.");
    }

    private bool WaitPresent(int seconds)
    {
        for (int i = 0; i < seconds && !stopping; i++) { if (Present()) return true; Thread.Sleep(1000); }
        return Present();
    }

    private static void Pnputil(string args)
    {
        var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
        { UseShellExecute = false, CreateNoWindow = true };
        using (var p = System.Diagnostics.Process.Start(info))
            if (!p.WaitForExit(90000)) TouchBarLog.Write("Wi-Fi recovery: pnputil " + args + " didn't finish.");
    }

    // The parent device (PCIe root port), read even while the Wi-Fi device itself is missing.
    private string Parent()
    {
        uint dn;
        if (CM_Locate_DevNodeW(out dn, pnpId, 1 /* CM_LOCATE_DEVNODE_PHANTOM */) != 0) return null;
        var key = new DEVPROPKEY { fmtid = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), pid = 8 };   // DEVPKEY_Device_Parent
        uint type, size = 1024;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(dn, ref key, out type, buf, ref size, 0) != 0) return null;
        return System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [System.Runtime.InteropServices.DllImport("cfgmgr32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [System.Runtime.InteropServices.DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);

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
