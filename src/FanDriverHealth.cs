using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using Microsoft.Win32;

// Why fan control may have stopped: the third-party SMC drivers (Macs Fan Control's AppleSMC,
// PawnIO) are signed kernel drivers of the kind Windows can block: the vulnerable driver
// blocklist, Memory integrity (HVCI) or another code integrity policy. Read-only checks.
internal static class FanDriverHealth
{
    internal sealed class Driver
    {
        internal string Name, File, State;
        internal bool Installed, Running, Blocked;
        internal string Reason;
    }

    internal static readonly string[] Names = { "AppleSMC", "PawnIO" };

    internal static List<Driver> Check()
    {
        var list = new List<Driver>();
        foreach (string name in Names) list.Add(Check(name));
        return list;
    }

    internal static Driver Check(string name)
    {
        var d = new Driver { Name = name };
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT State, ExitCode, PathName FROM Win32_SystemDriver WHERE Name = '" + name + "'"))
            using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject o in c)
                    using (o)
                    {
                        d.Installed = true;
                        d.State = Convert.ToString(o["State"]);
                        d.Running = d.State == "Running";
                        d.File = Path.GetFileName(Convert.ToString(o["PathName"]) ?? "");
                        int exit = Convert.ToInt32(o["ExitCode"] ?? 0);
                        // 1275 ERROR_DRIVER_BLOCKED, 577 ERROR_INVALID_IMAGE_HASH (signature refused);
                        // anything else is a normal stop.
                        if (!d.Running && (exit == 1275 || exit == 577))
                        { d.Blocked = true; d.Reason = exit == 1275 ? "Windows blocked the driver (error 1275)" : "Windows refused the driver's signature (error 577)"; }
                    }
        }
        catch (Exception) { }
        if (d.Installed && !d.Running && !d.Blocked && !String.IsNullOrEmpty(d.File))
        {
            string ci = CodeIntegrityBlock(d.File);
            if (ci != null) { d.Blocked = true; d.Reason = ci; }
        }
        return d;
    }

    // Code integrity logs a blocked driver load (3023 vulnerable driver blocklist, 3033/3077/3089
    // policy or signature) naming the file.
    private static string CodeIntegrityBlock(string file)
    {
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-CodeIntegrity/Operational", PathType.LogName,
                "*[System[(EventID=3023 or EventID=3033 or EventID=3077 or EventID=3089) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]")
            { ReverseDirection = true };
            using (var reader = new EventLogReader(query))
                for (EventRecord r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                    using (r)
                    {
                        string text = "";
                        try { text = r.FormatDescription() ?? ""; } catch (Exception) { }
                        foreach (EventProperty p in r.Properties) text += " " + p.Value;
                        if (text.IndexOf(file, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        return r.Id == 3023 ? "on Microsoft's vulnerable driver blocklist (Code Integrity event 3023)"
                            : "blocked by Windows code integrity (event " + r.Id + ", " + (r.TimeCreated.HasValue ? r.TimeCreated.Value.ToString("yyyy-MM-dd") : "recent") + ")";
                    }
        }
        catch (Exception) { }
        return null;
    }

    // Memory integrity (HVCI) on: some signed drivers no longer load.
    internal static bool? MemoryIntegrity()
    {
        try
        {
            using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard"))
            using (ManagementObjectCollection c = q.Get())
                foreach (ManagementObject o in c)
                    using (o)
                    {
                        var running = o["SecurityServicesRunning"] as uint[];
                        return running != null && Array.IndexOf(running, 2u) >= 0;
                    }
        }
        catch (Exception) { }
        return null;
    }

    internal static bool? VulnerableBlocklist()
    {
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Config"))
            {
                object v = k == null ? null : k.GetValue("VulnerableDriverBlocklistEnable");
                return v is int ? (int)v != 0 : (bool?)null;   // unset: Windows' default (on in recent builds)
            }
        }
        catch (Exception) { return null; }
    }

    // Lines for the diagnostic report; "PROBLEM:" lines are lifted to the top of the report.
    internal static void Report(System.Text.StringBuilder s, List<string> problems)
    {
        s.AppendLine("== Fan control drivers ==");

        foreach (Driver d in Check())
        {
            if (!d.Installed) { s.AppendLine("  " + d.Name + ": not installed"); continue; }
            // PawnIO starts on demand, so "Stopped" alone is normal; only a refused load is a problem.
            s.AppendLine("  " + d.Name + " (" + d.File + "): " + d.State + (d.Blocked ? " — BLOCKED: " + d.Reason : ""));
            if (d.Blocked) problems.Add("Fan control driver " + d.Name + ": " + d.Reason + ". Fans fall back to Apple's automatic control.");
        }
        bool? hvci = MemoryIntegrity(), list = VulnerableBlocklist();
        s.AppendLine("  Memory integrity (HVCI): " + (hvci == true ? "on" : hvci == false ? "off" : "unknown"));
        s.AppendLine("  Vulnerable driver blocklist: " + (list == true ? "on" : list == false ? "off" : "Windows default"));
        s.AppendLine();
    }
}
