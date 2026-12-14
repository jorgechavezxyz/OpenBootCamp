using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// Settings → Diagnostics: read-only hardware probes, a health summary, personal details removed,
// shown to the user before anything leaves the Mac. Sharing opens a prefilled GitHub issue;
// the full report is saved as a file to attach to it.
internal static class Probes
{
    internal const string Repo = "https://github.com/jorgechavezxyz/OpenBootCamp";

    private static void Wmi(StringBuilder s, string scope, string query, Action<ManagementObject> each)
    {
        try
        {
            using (var search = new ManagementObjectSearcher(scope, query))
            using (var items = search.Get())
                foreach (ManagementObject o in items) using (o) each(o);
        }
        catch (Exception ex) { s.AppendLine("  (unavailable: " + ex.Message.Trim() + ")"); }
    }

    private static string Str(object o) { return o == null ? "" : o is string[] ? String.Join(", ", (string[])o) : Convert.ToString(o).Trim(); }

    private static string Reg(RegistryHive hive, string path, string name)
    {
        try
        {
            using (var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (var key = root.OpenSubKey(path))
                return key == null ? null : Str(key.GetValue(name));
        }
        catch (Exception) { return null; }
    }

    // Installed programs whose name contains any of the words: "name version".
    private static List<string> Installed(params string[] words)
    {
        var found = new List<string>();
        foreach (string path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            try
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = root.OpenSubKey(path))
                    if (key != null)
                        foreach (string sub in key.GetSubKeyNames())
                            using (var app = key.OpenSubKey(sub))
                            {
                                string name = app == null ? null : Str(app.GetValue("DisplayName"));
                                if (String.IsNullOrEmpty(name)) continue;
                                foreach (string w in words)
                                    if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) { found.Add(name + " " + Str(app.GetValue("DisplayVersion"))); break; }
                            }
            }
            catch (Exception) { }
        return found;
    }

    private static string Service(string name)
    {
        try
        {
            using (var sc = new System.ServiceProcess.ServiceController(name))
                return sc.Status + ", " + sc.StartType;
        }
        catch (Exception) { return "not installed"; }
    }

    // The Touch Bar line of the summary, plus the device table it is based on.
    internal static string TouchBar(StringBuilder s, string devicePath)
    {
        s.AppendLine("== Apple USB devices ==");
        bool display = false; string displayDriver = null;
        Wmi(s, @"root\cimv2", "SELECT Name, PNPDeviceID, Service, Status, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID_05AC%'", o =>
        {
            string id = Str(o["PNPDeviceID"]);
            s.AppendLine("  " + Str(o["Name"]) + " | " + id + " | driver " + Str(o["Service"]) + " | " + Str(o["Status"]) + " | error " + Str(o["ConfigManagerErrorCode"]));
            // The display is interface 1 of the Touch Bar (PID 8302; 8102 on iBridge Macs).
            if ((id.IndexOf("PID_8302&MI_01", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("PID_8102&MI_01", StringComparison.OrdinalIgnoreCase) >= 0) && !display)
            { display = true; displayDriver = Str(o["Service"]); }
        });
        s.AppendLine("  Apple display driver (DFRDisplayKm): " + Service("DFRDisplayKm"));
        s.AppendLine("  openbootcamp Touch Bar service: " + Service(TouchBarService.Name));

        string reported = null;
        foreach (string line in LogTail(Path.Combine(Path.GetTempPath(), "T2Control-TouchBar.log"), 400))
        {
            Match m = Regex.Match(line, @"reported a (\d+) x (\d+) display");
            if (m.Success) reported = m.Groups[1].Value + "x" + m.Groups[2].Value;
        }
        string expected = TouchBarDisplay.Width + "x" + TouchBarDisplay.Height;
        if (!display) return "no Touch Bar display device found";
        if (String.Equals(displayDriver, "DFRDisplayKm", StringComparison.OrdinalIgnoreCase))
            return "display on Apple's driver (DFRDisplayKm): openbootcamp's Touch Bar is not set up, or a Boot Camp or Windows update put Apple's driver back. Run Touch Bar setup again.";
        if (displayDriver == "" && devicePath == null)
            return "display found with no driver (Device Manager error 28), so the Touch Bar is black: run Touch Bar setup, or reinstall Boot Camp's Touch Bar driver"
                + ", expected " + expected;
        return "display found, driver " + (displayDriver == "" ? "none" : displayDriver)
            + (devicePath != null ? ", in use by openbootcamp" : ", not in use by openbootcamp")
            + ", expected " + expected
            + (reported != null ? ", device reported " + reported + (reported == expected ? " ✓" : " ✗ (size mismatch)") : "");
    }

    internal static void Hardware(StringBuilder s)
    {
        s.AppendLine("== Firmware and security ==");
        Wmi(s, @"root\cimv2", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", o =>
            s.AppendLine("  Boot ROM: " + Str(o["SMBIOSBIOSVersion"]) + " (" + Str(o["ReleaseDate"]).Split('.')[0] + ")"));
        string sb = Reg(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        s.AppendLine("  Secure Boot: " + (sb == "1" ? "on" : sb == "0" ? "off" : "unknown"));
        s.AppendLine("  Firmware: " + (StartupFirmware.UsesUefi() ? "UEFI" : "legacy/unknown"));
        foreach (string p in Installed("Boot Camp", "PawnIO", "Macs Fan Control")) s.AppendLine("  Installed: " + p);
        s.AppendLine("  PawnIO driver: " + Service("PawnIO"));
        s.AppendLine("  Apple T2 / bridge devices:");
        Wmi(s, @"root\cimv2", "SELECT Name, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Name LIKE '%Apple%' OR Name LIKE '%Boot Camp%'", o =>
            s.AppendLine("    " + Str(o["Name"]) + " | " + Str(o["Service"]) + " | error " + Str(o["ConfigManagerErrorCode"])));

        s.AppendLine();
        s.AppendLine("== Battery ==");
        Wmi(s, @"root\wmi", "SELECT DesignedCapacity FROM BatteryStaticData", o => s.AppendLine("  Design capacity: " + Str(o["DesignedCapacity"]) + " mWh"));
        Wmi(s, @"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", o => s.AppendLine("  Full charge capacity: " + Str(o["FullChargedCapacity"]) + " mWh"));
        Wmi(s, @"root\wmi", "SELECT CycleCount FROM BatteryCycleCount", o => s.AppendLine("  Cycle count: " + Str(o["CycleCount"])));
        Wmi(s, @"root\wmi", "SELECT PowerOnline, ChargeRate, DischargeRate, RemainingCapacity FROM BatteryStatus", o =>
            s.AppendLine("  Status: " + (Convert.ToBoolean(o["PowerOnline"]) ? "on power" : "on battery") + ", remaining " + Str(o["RemainingCapacity"])
                + " mWh, charge " + Str(o["ChargeRate"]) + " mW, discharge " + Str(o["DischargeRate"]) + " mW"));

        s.AppendLine();
        s.AppendLine("== Audio ==");
        Wmi(s, @"root\cimv2", "SELECT Name, Manufacturer, Status FROM Win32_SoundDevice", o =>
            s.AppendLine("  " + Str(o["Name"]) + " | " + Str(o["Manufacturer"]) + " | " + Str(o["Status"])));
        s.AppendLine();
        s.AppendLine("== Wi-Fi and Bluetooth ==");
        Wmi(s, @"root\cimv2", "SELECT Name, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Name LIKE '%Wireless%' OR Name LIKE '%Wi-Fi%' OR Name LIKE '%802.11%' OR Name LIKE '%Broadcom%' OR Name LIKE '%Bluetooth%'", o =>
            s.AppendLine("  " + Str(o["Name"]) + " | " + Str(o["Service"]) + " | error " + Str(o["ConfigManagerErrorCode"])));
        s.AppendLine();
        s.AppendLine("== Keyboard, trackpad and other input ==");
        Wmi(s, @"root\cimv2", "SELECT Name, PNPDeviceID, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass = 'HIDClass' OR PNPClass = 'Keyboard' OR PNPClass = 'Mouse'", o =>
        {
            string id = Str(o["PNPDeviceID"]);
            if (id.IndexOf("05AC", StringComparison.OrdinalIgnoreCase) < 0 && id.IndexOf("APP", StringComparison.OrdinalIgnoreCase) < 0) return;
            s.AppendLine("  " + Str(o["Name"]) + " | " + id + " | " + Str(o["Service"]) + " | error " + Str(o["ConfigManagerErrorCode"]));
        });
    }

    internal static string[] LogTail(string path, int count)
    {
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                string[] lines = reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length <= count) return lines;
                var tail = new string[count];
                Array.Copy(lines, lines.Length - count, tail, 0, count);
                return tail;
            }
        }
        catch (Exception) { return new string[0]; }
    }

    // Elevated (--service-log <file>): copy the end of the service's Touch Bar log for the report.
    internal static int CopyServiceLog(string token)
    {
        string windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
        var lines = new List<string>();
        foreach (string log in new[] { Path.Combine(windir, @"Temp\T2Control-TouchBar.log"), Path.Combine(windir, @"SystemTemp\T2Control-TouchBar.log") })
        {
            string[] tail = LogTail(log, 80);
            if (tail.Length == 0) continue;
            lines.Add("-- service log " + log + " (last " + tail.Length + " lines) --");
            lines.AddRange(tail);
        }
        if (lines.Count == 0) lines.Add("-- service log: none found --");
        HelperOutput.Write(token, lines);
        return 0;
    }

    // Names that are also ordinary words in the report: removing them would remove "MacBook",
    // "Apple" or "User" everywhere, and they identify nobody.
    internal static bool CommonName(string name)
    {
        return Regex.IsMatch(name, @"^(mac|macbook|macbook-?pro|macbook-?air|imac|mac-?mini|mac-?pro|apple|user|admin|administrator|owner|pc|windows|bootcamp|boot-?camp)$", RegexOptions.IgnoreCase);
    }

    // Serial numbers, user and computer names, MAC addresses.
    internal static string Redact(string text)
    {
        var secrets = new List<string>();
        try
        {
            using (var search = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS"))
            using (var items = search.Get())
                foreach (ManagementObject o in items) using (o) secrets.Add(Str(o["SerialNumber"]));
            using (var search = new ManagementObjectSearcher("SELECT IdentifyingNumber, UUID FROM Win32_ComputerSystemProduct"))
            using (var items = search.Get())
                foreach (ManagementObject o in items) using (o) { secrets.Add(Str(o["IdentifyingNumber"])); secrets.Add(Str(o["UUID"])); }
        }
        catch (Exception) { }
        text = text.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%");
        foreach (string secret in secrets)
            if (secret.Length >= 6) text = Regex.Replace(text, Regex.Escape(secret), "[serial]", RegexOptions.IgnoreCase);
        foreach (string name in new[] { Environment.MachineName, Environment.UserName })
            if (name.Length >= 3 && !CommonName(name)) text = Regex.Replace(text, @"\b" + Regex.Escape(name) + @"\b", "[name]", RegexOptions.IgnoreCase);
        // A USB instance ID without '&' is the device's own serial number (e.g. USB\VID_05AC&PID_0277\FM78...).
        text = Regex.Replace(text, @"(\\VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}\\)(?!0+\b)([^\\&\s|]+)(?=[\s|]|$)", "$1[serial]", RegexOptions.Multiline);
        return Regex.Replace(text, @"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", "[mac]");
    }
}

// Elevated helpers (--boot-entries, --service-log) hand results back through a file. The caller
// passes only a random token; the helper writes ProgramData\openbootcamp\helper\<token>.txt
// itself (new file only, never through a link), so it can't be pointed at another file.
internal static class HelperOutput
{
    private static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"openbootcamp\helper"); } }

    internal static string NewToken() { return Guid.NewGuid().ToString("N"); }

    internal static string PathFor(string token)
    {
        if (token == null || !Regex.IsMatch(token, "^[0-9a-f]{32}$")) throw new ArgumentException("Invalid helper token.");
        return Path.Combine(Folder, token + ".txt");
    }

    // Elevated side.
    internal static void Write(string token, IEnumerable<string> lines)
    {
        string file = PathFor(token);
        Directory.CreateDirectory(Folder);
        foreach (string dir in new[] { Path.GetDirectoryName(Folder), Folder })
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new IOException("Helper folder is a link: " + dir);
        foreach (string old in Directory.GetFiles(Folder, "*.txt"))
            try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1)) File.Delete(old); } catch (Exception) { }
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            foreach (string line in lines) writer.WriteLine(line);
    }

    // Caller side: runs the helper elevated and returns its output, or null if UAC was declined.
    internal static string[] Run(string argument)
    {
        string token = NewToken();
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, argument + " " + token) { UseShellExecute = true, Verb = "runas" }))
            {
                if (!p.WaitForExit(60000)) throw new TimeoutException("The administrator helper did not finish in time.");
                if (p.ExitCode != 0) throw new IOException("The administrator helper failed (exit " + p.ExitCode + ").");
            }
            return File.ReadAllLines(PathFor(token), Encoding.UTF8);
        }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode == 1223) return null; throw; }
    }
}

internal sealed partial class ControlPanel
{
    // Collects the report off the UI thread. touch = the Touch Bar status read on the UI thread.
    private string DiagnosticReport(string touch, string serviceLog)
    {
        var probes = new StringBuilder();
        string touchLine = Probes.TouchBar(probes, touchBarPath);
        probes.AppendLine();
        Probes.Hardware(probes);
        var problems = new List<string>();
        FanDriverHealth.Report(probes, problems);

        var s = new StringBuilder();
        if (problems.Count > 0)
        {
            s.AppendLine("=== Problems found ===");
            foreach (string p in problems) s.AppendLine("! " + p);
            s.AppendLine();
        }
        s.AppendLine("=== Summary ===");
        s.AppendLine("Mac:        " + (MacModels.Current != null ? MacModels.Current.Id + " · " + MacModels.Current.Name : model));
        s.AppendLine("App:        openbootcamp " + Application.ProductVersion);
        s.AppendLine("Touch Bar:  " + touchLine);
        try
        {
            PowerState p = PowerClient.Get();
            s.AppendLine("Power:      " + (p.Available ? "control working, PL1 " + p.Pl1 + " W / PL2 " + p.Pl2 + " W" : "not available: " + p.Error));
        }
        catch (Exception ex) { s.AppendLine("Power:      error " + ex.Message); }
        s.AppendLine();
        s.AppendLine("=== System check ===");
        s.Append(ChecksText(BuildChecks(touch)));
        s.AppendLine();
        s.AppendLine("=== Probes ===");
        s.Append(probes);
        s.AppendLine();
        s.AppendLine("=== Hardware report ===");
        s.Append(BuildReport());
        if (serviceLog != null) { s.AppendLine(); s.AppendLine(serviceLog); }
        return Probes.Redact(s.ToString());
    }

    private void ShowDiagnostics()
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Diagnostic report", 720, 620))
        {
            const int M = 20, W = 680;
            Place(dialog, new Header("\uE9D9", "Diagnostic report"), M, 16, W, 30);
            Place(dialog, new Caption("Review it first: serial numbers, your user and computer names and MAC addresses are removed. Nothing is sent until you submit the GitHub issue yourself.", 9.5f, Theme.Muted), M, 52, W, 40);
            var box = Place(dialog, new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(24, 24, 24), ForeColor = Color.Gainsboro,
                BorderStyle = BorderStyle.FixedSingle, Text = "Running probes…"
            }, M, 98, W, 400);
            var admin = Place(dialog, new Check("Include the Touch Bar service log (asks for administrator)"), M, 508, W, 28);
            var share = Place(dialog, new FlatButton("\uE898", "Save and open GitHub issue", true), M, 552, 300, 38);
            var copy = Place(dialog, new FlatButton("\uE8C8", "Copy"), M + 310, 552, 120, 38);
            var note = Place(dialog, new Caption("", 9, Theme.Muted), M + 440, 552, W - 440, 40);
            share.Enabled = copy.Enabled = admin.Enabled = false;
            string touch = touchBarPath == null ? null
                : touchBarHost != null ? touchBarHost.Status + (touchBarHost.FnSupported ? " Fn key tracked." : "") : "Windows driver installed";
            string serviceLog = null, report = null;

            Action collect = async delegate
            {
                share.Enabled = copy.Enabled = admin.Enabled = false;
                box.Text = "Running probes…";
                try { report = await System.Threading.Tasks.Task.Run(() => DiagnosticReport(touch, serviceLog)); }
                catch (Exception ex) { report = "Report unavailable: " + ex.Message; }
                if (dialog.IsDisposed) return;
                box.Text = report;
                share.Enabled = copy.Enabled = true;
                admin.Enabled = serviceLog == null;
            };
            dialog.Shown += delegate { collect(); };

            admin.CheckedChanged += async delegate
            {
                if (!admin.Checked || serviceLog != null) return;
                try
                {
                    string[] lines = await System.Threading.Tasks.Task.Run(() => HelperOutput.Run("--service-log"));
                    if (dialog.IsDisposed) return;
                    if (lines == null) { admin.Checked = false; return; }   // UAC declined
                    serviceLog = String.Join(Environment.NewLine, lines);
                    collect();
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed) { admin.Checked = false; note.Text = "Couldn't read the service log: " + ex.Message; }
                }
            };

            copy.Click += delegate
            {
                try { Clipboard.SetText(report); note.Text = "Copied."; }
                catch (System.Runtime.InteropServices.ExternalException) { note.Text = "The clipboard is busy. Try again."; }
            };

            share.Click += delegate
            {
                // GitHub issue links can't carry a file, and long links get cut off: the issue gets the
                // summary, and the full report is saved for the user to drag into it.
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string file = Path.Combine(folder, "openbootcamp-report-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm") + ".txt");
                try { File.WriteAllText(file, report, Encoding.UTF8); }
                catch (Exception ex) { note.Text = "Couldn't save the report: " + ex.Message; return; }
                int end = report.IndexOf("=== System check", StringComparison.Ordinal);
                string summary = end > 0 ? report.Substring(0, end).Trim() : "";
                string body = "**What happened?**\n\n\n**What did you expect?**\n\n\n**Report summary**\n```\n" + summary + "\n```\n\n"
                    + "**Full report:** drag `" + Path.GetFileName(file) + "` (in your Documents folder) here.\n";
                string url = Probes.Repo + "/issues/new?labels=bug&title=" + Uri.EscapeDataString("[" + (MacModels.Current != null ? MacModels.Current.Id : "Mac") + "] ")
                    + "&body=" + Uri.EscapeDataString(body);
                OpenAsUser(url);
                try { using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + file + "\"") { UseShellExecute = false })) { } } catch (Exception) { }
                note.Text = "Saved to Documents. Drag the file into the issue, then submit it.";
            };
            Theme.ShowScaled(dialog, this);
        }
    }
}
