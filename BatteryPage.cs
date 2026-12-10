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
    private void BuildBattery(TableLayoutPanel page)
    {
        var summary = LabelFor(preview ? "Preview mode" : "Reading Windows battery telemetry…", 11, Muted);
        AddRow(page, summary, 52);
        var readings = new TextBox
        {
            Dock = DockStyle.Fill, BackColor = Surface, ForeColor = ForeColor,
            BorderStyle = BorderStyle.FixedSingle, Multiline = true,
            ReadOnly = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "Battery health readings"
        };
        AddRow(page, readings, 176);
        var buttons = ButtonRow();
        var refresh = Action("Refresh battery", true);
        refresh.Enabled = !preview;
        buttons.Controls.Add(refresh);
        var processor = Action("CPU limits");
        processor.Enabled = !preview;
        processor.Click += delegate { ShowProcessorPower(); };
        buttons.Controls.Add(processor);
        var limit = Action("Charge limit");
        limit.Enabled = !preview && String.Equals(model, "MacBookPro15,2", StringComparison.OrdinalIgnoreCase);
        limit.Click += async delegate
        {
            limit.Enabled = false;
            try { await ShowChargeLimit(); }
            finally { if (!limit.IsDisposed) limit.Enabled = true; }
        };
        buttons.Controls.Add(limit);
        AddRow(page, buttons, 51);

        Func<Task> update = async delegate
        {
            refresh.Enabled = false;
            summary.Text = ReadBatteryStatus();
            try
            {
                string result = await Task.Run((Func<string>)ReadBatteryHealth);
                if (!readings.IsDisposed)
                    readings.Text = result;
            }
            catch (Exception ex)
            {
                if (!readings.IsDisposed)
                    readings.Text = "Battery health unavailable. " + ex.Message;
            }
            finally
            {
                if (!refresh.IsDisposed)
                    refresh.Enabled = true;
            }
        };
        refresh.Click += async delegate { await update(); };
        if (!preview)
            refresh.PerformClick();
    }

    private async Task ShowChargeLimit()
    {
        const string title = "Firmware charge limit";
        if (!IsAdministrator())
        {
            if (MessageBox.Show(this, "Read the Apple SMC charge limit as administrator? The current signed driver supports reading only.",
                title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            try
            {
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--charge-limit")
                {
                    UseShellExecute = true, Verb = "runas"
                })) { }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223)
                    MessageBox.Show(this, ex.Message, title);
            }
            return;
        }
        try
        {
            int limit = await Task.Run((Func<int>)CoolingHardware.ReadChargeCeiling);
            if (!IsDisposed)
                MessageBox.Show(this, "Current SMC charge limit: " + limit + "%. Changing it requires a signed module with charge-limit support.", title);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message, title);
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

    private static uint? BatteryValue(XmlNode battery, string key, XmlNamespaceManager ns)
    {
        XmlNode value = battery.SelectSingleNode("b:" + key, ns);
        uint parsed;
        return value != null && UInt32.TryParse(value.InnerText, NumberStyles.None,
            CultureInfo.InvariantCulture, out parsed) && parsed > 0 && parsed < UInt32.MaxValue
            ? (uint?)parsed : null;
    }
}
