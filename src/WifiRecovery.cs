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

    internal static WifiRecovery Start()
    {
        var r = new WifiRecovery();
        r.Begin();
        return r;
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
            string message = "";
            try { if (e.EventRecord != null) { message = e.EventRecord.FormatDescription() ?? ""; e.EventRecord.Dispose(); } }
            catch (Exception) { }
            ThreadPool.QueueUserWorkItem(_ => Recover("driver reported: " + message.Trim()));
        };
        watcher.Enabled = true;
        TouchBarLog.Write("Wi-Fi recovery watching " + service + ".");
    }

    // Called after resume too: a Wi-Fi device left in an error state is restarted.
    internal void CheckDevice()
    {
        if (pnpId == null) return;
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPDeviceID = '" + pnpId.Replace("\\", "\\\\").Replace("'", "") + "'"))
                foreach (ManagementObject d in q.Get())
                    using (d)
                    {
                        int code = Convert.ToInt32(d["ConfigManagerErrorCode"]);
                        // 10 cannot start, 31 driver not working, 43 device reported a problem.
                        // Others (22 = disabled by the user, ...) are left alone.
                        if (code == 10 || code == 31 || code == 43)
                            Recover("device problem code " + code);
                    }
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi check: " + ex.Message); }
    }

    private void Recover(string reason)
    {
        if (!Enabled) { TouchBarLog.Write("Wi-Fi failure (recovery off): " + reason); return; }
        if (stopping || !Monitor.TryEnter(gate)) return;   // a recovery is already running
        try
        {
            DateTime now = DateTime.UtcNow;
            if (now - last < TimeSpan.FromSeconds(90)) return;           // one failure often logs several events
            if (now - windowStart > TimeSpan.FromHours(1)) { windowStart = now; recentCount = 0; }
            if (recentCount >= 4) { TouchBarLog.Write("Wi-Fi recovery paused: 4 restarts in the last hour."); return; }
            recentCount++;
            TouchBarLog.Write("Wi-Fi failure, restarting the adapter: " + reason);
            Publish("busy", "Restarting the Wi-Fi adapter. This can take a minute or two.");
            bool ok = false;
            string detail;
            try
            {
                using (ManagementObject adapter = Adapter())
                {
                    if (adapter == null) throw new InvalidOperationException("The Wi-Fi adapter is missing.");
                    uint rc = Convert.ToUInt32(adapter.InvokeMethod("Disable", null));
                    if (rc != 0) throw new InvalidOperationException("Windows refused to turn the adapter off (code " + rc + ").");
                    Thread.Sleep(3000);
                    rc = Convert.ToUInt32(adapter.InvokeMethod("Enable", null));
                    if (rc != 0) throw new InvalidOperationException("Windows refused to turn the adapter back on (code " + rc + ").");
                }
                for (int i = 0; i < 30 && !ok && !stopping; i++)
                {
                    Thread.Sleep(1000);
                    ok = AdapterWorking();
                }
                detail = ok ? "Wi-Fi was restarted and is working again." : "Wi-Fi was restarted but hasn't come back yet.";
            }
            catch (Exception ex) { detail = "Restarting Wi-Fi failed: " + ex.Message; }
            last = DateTime.UtcNow;
            TouchBarLog.Write("Wi-Fi recovery: " + detail);
            Publish(ok ? "ok" : "fail", detail);
        }
        finally { Monitor.Exit(gate); }
    }

    private volatile bool stopping;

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

    private ManagementObject Adapter()
    {
        using (var q = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkAdapter WHERE PNPDeviceID = '" + pnpId.Replace("\\", "\\\\").Replace("'", "") + "'"))
            foreach (ManagementObject a in q.Get()) return a;
        return null;
    }

    private bool AdapterWorking()
    {
        using (ManagementObject a = Adapter())
        {
            if (a == null) return false;
            object status = a["NetConnectionStatus"];   // 2 connected, 7 media disconnected (radio up, no network)
            int s = status == null ? -1 : Convert.ToInt32(status);
            return s == 2 || s == 7;
        }
    }

    private static bool FindAdapter(out string service, out string pnp)
    {
        service = pnp = null;
        try
        {
            using (var q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT PnPDeviceID FROM MSFT_NetAdapter WHERE NdisPhysicalMedium = 9 AND HardwareInterface = TRUE"))
                foreach (ManagementObject a in q.Get())
                    using (a) { pnp = Convert.ToString(a["PnPDeviceID"]); break; }
            if (String.IsNullOrEmpty(pnp)) return false;
            using (var q = new ManagementObjectSearcher("SELECT ServiceName FROM Win32_NetworkAdapter WHERE PNPDeviceID = '" + pnp.Replace("\\", "\\\\").Replace("'", "") + "'"))
                foreach (ManagementObject a in q.Get())
                    using (a) { service = Convert.ToString(a["ServiceName"]); break; }
            return !String.IsNullOrEmpty(service);
        }
        catch (Exception ex) { TouchBarLog.Write("Wi-Fi adapter lookup: " + ex.Message); return false; }
    }

    public void Dispose()
    {
        stopping = true;
        if (watcher != null) watcher.Enabled = false;
        if (!Monitor.TryEnter(gate, 10000)) return;   // let a running restart finish first
        Monitor.Exit(gate);
        if (watcher != null) { watcher.Enabled = false; watcher.Dispose(); watcher = null; }
        if (recovered != null) { recovered.Dispose(); recovered = null; }
    }
}
