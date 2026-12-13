using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

internal sealed partial class ControlPanel
{
    private async Task ShowChargeLimit()
    {
        int current = 0;
        string error = null;
        try { current = await Task.Run(() => PowerClient.Charge(0)); }
        catch (Exception ex) { error = ex.Message; }
        if (IsDisposed) return;
        using (Form dialog = Theme.NewWindow("Charge limit", 380, 250))
        {
            const int M = 20, Wd = 340;
            Place(dialog, new Header("", "Battery charge limit"), M, 16, Wd, 30);
            Place(dialog, new Caption("Stop charging at", 10.5f), M, 56, Wd - 70, 24);
            var value = Place(dialog, new Caption(current > 0 ? current + " %" : "—", 10.5f, null, true), M + Wd - 70, 56, 70, 24);
            value.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
            var slider = Place(dialog, new Slider { Minimum = ChargeLimit.Min, Maximum = ChargeLimit.Max, Step = 1,
                Value = current > 0 ? current : 80, AccessibleName = "Charge limit" }, M - 4, 82, Wd + 8, 28);
            slider.ValueChanged += delegate { value.Text = slider.Value + " %"; };
            var note = Place(dialog, new Caption(error ?? "Stored in the Mac's SMC, so it also applies while the Mac is off or running macOS or Linux. 80 % is a good everyday limit.",
                9f, error == null ? Theme.Muted : Theme.Red), M, 118, Wd, 52);
            var full = Place(dialog, new FlatButton("", "Charge to 100 %"), M, 186, (Wd - 8) / 2, 38);
            var apply = Place(dialog, new FlatButton("", "Apply", true), M + (Wd + 8) / 2, 186, (Wd - 8) / 2, 38);
            slider.Enabled = apply.Enabled = full.Enabled = error == null && !preview;
            Func<int, Task> set = async percent =>
            {
                apply.Enabled = full.Enabled = false;
                try
                {
                    int now = await Task.Run(() => PowerClient.Charge(percent));
                    if (IsDisposed) return;
                    status.Text = "Charge limit set to " + now + " %.";
                    if (!dialog.IsDisposed) dialog.Close();
                }
                catch (Exception ex) { if (dialog.IsDisposed) return; note.ForeColor = Theme.Red; note.Text = ex.Message; apply.Enabled = full.Enabled = true; }
            };
            apply.Click += async delegate { await set(slider.Value); };
            full.Click += async delegate { await set(100); };
            Theme.ShowScaled(dialog, this);
        }
    }

    private static string ReadBatteryStatus()
    {
        PowerStatus status = SystemInformation.PowerStatus;
        BatteryChargeStatus state = status.BatteryChargeStatus;
        if (state != BatteryChargeStatus.Unknown && (state & BatteryChargeStatus.NoSystemBattery) != 0)
            return "No system battery detected.";

        string charge = state == BatteryChargeStatus.Unknown
            ? "Charge unavailable" : status.BatteryLifePercent.ToString("P0");
        if (state != BatteryChargeStatus.Unknown && (state & BatteryChargeStatus.Charging) != 0)
            return charge + "  ·  Charging";
        if (status.PowerLineStatus == PowerLineStatus.Online)
            return charge + "  ·  Plugged in";
        if (status.PowerLineStatus == PowerLineStatus.Offline)
            return charge + "  ·  On battery";
        return charge;
    }

    private static string ReadBatteryHealth()
    {
        string reportPath = Path.Combine(Path.GetTempPath(), "T2ControlBattery-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                "/batteryreport /xml /output \"" + reportPath + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (Process process = Process.Start(command))
            {
                if (!process.WaitForExit(15000))
                {
                    if (!process.HasExited)
                        process.Kill();
                    process.WaitForExit();
                    throw new TimeoutException("Windows did not finish collecting battery information.");
                }
                if (process.ExitCode != 0)
                    throw new IOException("Windows battery report returned code " + process.ExitCode + ".");
            }

            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(reportPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                document.Load(reader);
            return FormatBatteryHealth(document);
        }
        finally
        {
            try { File.Delete(reportPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string FormatBatteryHealth(XmlDocument document)
    {
        var ns = new XmlNamespaceManager(document.NameTable);
        ns.AddNamespace("b", document.DocumentElement.NamespaceURI);
        XmlNodeList batteries = document.SelectNodes("/b:BatteryReport/b:Batteries/b:Battery", ns);
        if (batteries.Count == 0)
            return "Windows did not report an installed battery.";

        var output = new StringBuilder();
        for (int i = 0; i < batteries.Count; i++)
        {
            XmlNode battery = batteries[i];
            if (batteries.Count > 1)
            {
                if (i > 0)
                    output.AppendLine();
                output.AppendLine("Battery " + (i + 1));
            }
            uint? design = BatteryValue(battery, "DesignCapacity", ns);
            uint? full = BatteryValue(battery, "FullChargeCapacity", ns);
            uint? cycles = BatteryValue(battery, "CycleCount", ns);
            if ((!cycles.HasValue || cycles.Value == 0) && batteries.Count == 1) cycles = SmcCycleCount() ?? cycles;
            XmlNode relativeNode = battery.SelectSingleNode("b:RelativeCapacity", ns);
            string relative = relativeNode == null ? "" : relativeNode.InnerText;
            string unit = relative == "true" || relative == "1" ? " (relative)" : " mWh";
            output.AppendLine("Health estimate: " + (design.HasValue && full.HasValue
                ? ((double)full.Value / design.Value).ToString("P1") : "Unavailable"));
            output.AppendLine("Design capacity: " + (design.HasValue ? design.Value.ToString("N0") + unit : "Unavailable"));
            output.AppendLine("Full charge capacity: " + (full.HasValue ? full.Value.ToString("N0") + unit : "Unavailable"));
            output.AppendLine("Charge cycles: " + (cycles.HasValue ? cycles.Value.ToString("N0") : "Unavailable"));
        }
        return output.ToString().TrimEnd();
    }

    // Apple's battery driver doesn't give Windows a cycle count; the SMC has it in B0CT, a
    // big-endian ui16 (0x0008 on a battery a month old). Readable without elevation through the
    // fan-control SMC driver, when it is installed.
    private static uint? SmcCycleCount()
    {
        try
        {
            if (!MfcSmc.Available()) return null;
            using (Microsoft.Win32.SafeHandles.SafeFileHandle h = MfcSmc.Open())
            {
                if (h == null) return null;
                byte[] v = MfcSmc.ReadKey(h, 0x10, "B0CT", 2);
                uint count = (uint)(v[0] << 8 | v[1]);
                return count < 20000 ? count : (uint?)null;
            }
        }
        catch (Exception) { return null; }
    }

    private static uint? BatteryValue(XmlNode battery, string key, XmlNamespaceManager ns)
    {
        XmlNode value = battery.SelectSingleNode("b:" + key, ns);
        uint parsed;
        return value != null && UInt32.TryParse(value.InnerText, NumberStyles.None,
            CultureInfo.InvariantCulture, out parsed) && parsed > 0 && parsed < UInt32.MaxValue
            ? (uint?)parsed : null;
    }
}
