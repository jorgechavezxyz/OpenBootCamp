using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed partial class ControlPanel : Form
{
    private static readonly Color Background = Color.FromArgb(28, 26, 25);
    private static readonly Color Surface = Color.FromArgb(46, 41, 38);
    private static readonly Color Accent = Color.FromArgb(250, 181, 126);
    private static readonly Color Muted = Color.FromArgb(221, 204, 191);
    static ControlPanel() { EmbeddedDependencies.Register(); }

    private readonly Panel content = new Panel();
    private readonly Button coolingTab = Action("Cooling");
    private readonly Button touchBarTab = Action("Touch Bar");
    private readonly Button batteryTab = Action("Battery");
    private readonly Button diagnosticsTab = Action("Diagnostics");
    private readonly string manufacturer = ReadRegistry(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer");
    private readonly string model = ReadRegistry(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
    private readonly bool preview;
    private NotifyIcon trayIcon;
    private bool readingFans;
    private bool autoRefreshCooling;
    private System.Threading.CancellationTokenSource fanControlStop;
    private bool coolingReady;
    private CoolingReading lastCoolingReading;
    private bool coolingNeedsAdmin;
    private Button coolingAction;
    private readonly int[][] fanCurves = { DefaultCurve(), DefaultCurve() };

    internal static int[] DefaultCurve()
    {
        return new[] { 20, 25, 35, 50, 65, 80, 90, 100 };
    }
    private readonly System.Collections.Generic.List<double[]> samples = new System.Collections.Generic.List<double[]>();
    private TextBox report;
    private Button scan;
    private Button copy;
    private string lastReport;
    private bool scanning;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--fan-boost-worker")
        {
            Environment.ExitCode = FanBoostWorker.Run(args);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var panel = new ControlPanel(Array.IndexOf(args, "--preview") >= 0))
        {
            if (Array.IndexOf(args, "--touch-bar") >= 0)
                panel.ShowPage(1);
            if (Array.IndexOf(args, "--read-fans") >= 0)
                panel.Shown += delegate { panel.coolingAction.PerformClick(); };
            if (Array.IndexOf(args, "--startup-disk") >= 0 && !panel.preview)
                panel.Shown += delegate { panel.ShowStartupDisk(); panel.Close(); };
            if (Array.IndexOf(args, "--charge-limit") >= 0 && !panel.preview)
                panel.Shown += async delegate { await panel.ShowChargeLimit(); panel.Close(); };
            Application.Run(panel);
        }
    }

    private ControlPanel(bool preview)
    {
        this.preview = preview;
        Text = "T2 Control";
        ClientSize = new Size(482, 452);
        MinimumSize = new Size(468, 484);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Color.WhiteSmoke;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var sidebar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = false,
            BackColor = Surface, Padding = new Padding(9, 9, 8, 0), Margin = Padding.Empty
        };

        coolingTab.Click += delegate { if (!readingFans && !touchBarTransferInProgress) ShowPage(0); };
        diagnosticsTab.Click += delegate { if (!readingFans && !touchBarTransferInProgress) ShowPage(3); };
        sidebar.Controls.Add(coolingTab);
        touchBarTab.Click += delegate { if (!readingFans && !touchBarTransferInProgress) ShowPage(1); };
        sidebar.Controls.Add(touchBarTab);
        batteryTab.Click += delegate { if (!readingFans && !touchBarTransferInProgress) ShowPage(2); };
        sidebar.Controls.Add(batteryTab);
        sidebar.Controls.Add(diagnosticsTab);
        content.Dock = DockStyle.Fill;
        content.Margin = Padding.Empty;
        layout.Controls.Add(sidebar, 0, 0);
        layout.Controls.Add(content, 0, 1);
        Controls.Add(layout);
        if (!preview)
            SetUpTray();
        ShowPage(0);
    }


    private void SetUpTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open T2 Control", null, delegate { OpenFromTray(); });
        menu.Items.Add("Exit", null, delegate { Close(); });
        trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application, Text = Text, ContextMenuStrip = menu, Visible = true
        };
        trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                OpenFromTray();
        };
    }

    private void OpenFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (trayIcon != null && WindowState == FormWindowState.Minimized)
            Hide();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (fanControlStop != null)
        {
            fanControlStop.Cancel();
            e.Cancel = true;
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int PowerBroadcast = 0x0218;
        const int Suspend = 0x0004;
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == Suspend && fanControlStop != null)
            fanControlStop.Cancel();
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            StopTouchBarInput();
        if (disposing && trayIcon != null)
        {
            trayIcon.Visible = false;
            trayIcon.ContextMenuStrip.Dispose();
            trayIcon.Dispose();
            trayIcon = null;
        }
        base.Dispose(disposing);
    }

    private void ShowPage(int selectedPage)
    {
        content.SuspendLayout();
        while (content.Controls.Count > 0)
            content.Controls[0].Dispose();

        Button[] navigation = { coolingTab, touchBarTab, batteryTab, diagnosticsTab };
        for (int i = 0; i < navigation.Length; i++)
        {
            navigation[i].BackColor = i == selectedPage ? Accent : Background;
            navigation[i].ForeColor = i == selectedPage ? Background : Color.WhiteSmoke;
        }

        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true,
            Padding = new Padding(16, 10, 16, 14)
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(page);
        AddRow(page, LabelFor(new[] { "Fans", "Touch Bar", "Battery", "Diagnostics" }[selectedPage], 22, Color.WhiteSmoke), 46);
        if (selectedPage == 0)
            BuildCooling(page);
        else if (selectedPage == 1)
            BuildTouchBar(page);
        else if (selectedPage == 2)
            BuildBattery(page);
        else
            BuildDiagnostics(page);
        content.ResumeLayout(true);
    }

    private void BuildCooling(TableLayoutPanel page)
    {
        bool supported = String.Equals(manufacturer, "Apple Inc.", StringComparison.OrdinalIgnoreCase)
            && String.Equals(model, "MacBookPro15,2", StringComparison.OrdinalIgnoreCase);

        var temperature = LabelFor(TemperatureText(), 11, Accent);
        AddRow(page, temperature, 33);
        AddFanPlot(page, 0);
        AddFanPlot(page, 1);
        var status = LabelFor(preview ? "Preview mode. Hardware readings are disabled."
            : !supported ? "Requires a MacBookPro15,2."
            : coolingReady ? "Refresh to add another RPM sample."
            : "Set up cooling to prepare the driver and read both fans.", 10, Muted);
        AddRow(page, status, 43);

        var buttons = ButtonRow();
        var action = Action(CoolingActionText(), true);
        coolingAction = action;
        action.Enabled = supported && !preview;
        buttons.Controls.Add(action);
        var curves = Action("Edit fan curves");
        curves.Click += delegate
        {
            using (var editor = new FanCurveEditor(fanCurves, Background, Surface, Accent, Muted))
                editor.ShowDialog(this);
        };
        buttons.Controls.Add(curves);
        AddRow(page, buttons, 45);
        var options = ButtonRow();
        var live = new CheckBox
        {
            Text = "Auto-refresh", AutoSize = true, Checked = autoRefreshCooling,
            Enabled = supported && !preview, Margin = new Padding(0, 8, 8, 0)
        };
        var details = Action("Fan details");
        details.Enabled = coolingReady;
        options.Controls.Add(live);
        options.Controls.Add(details);
        var boost = Action("Boost fans");
        boost.Enabled = coolingReady;
        options.Controls.Add(boost);
        var applyCurve = Action("Apply curves");
        applyCurve.Enabled = coolingReady;
        options.Controls.Add(applyCurve);
        foreach (Button option in new[] { details, boost, applyCurve })
        {
            option.MinimumSize = new Size(80, 38);
            option.Padding = new Padding(3, 0, 3, 0);
            option.Margin = new Padding(0, 0, 4, 4);
        }
        AddRow(page, options, 45);
        var timer = new Timer { Interval = 3000, Enabled = autoRefreshCooling && supported && !preview };
        timer.Tick += delegate
        {
            if (Visible && coolingReady && !readingFans)
                action.PerformClick();
        };
        live.CheckedChanged += delegate { timer.Enabled = autoRefreshCooling = live.Checked; };
        page.Disposed += delegate { timer.Dispose(); };
        Func<Button, bool, Task> startControl = async (button, useCurves) =>
        {
            if (fanControlStop != null)
            {
                fanControlStop.Cancel();
                button.Enabled = false;
                status.Text = "Restoring automatic control…";
                return;
            }
            if (readingFans || !coolingReady)
                return;

            int[][] selectedCurves = null;
            if (useCurves)
            {
                try { CoolingHardware.ValidateCurves(fanCurves); }
                catch (ArgumentException ex)
                {
                    status.Text = ex.Message;
                    return;
                }
                selectedCurves = new[] { (int[])fanCurves[0].Clone(), (int[])fanCurves[1].Clone() };
            }

            readingFans = true;
            action.Enabled = details.Enabled = curves.Enabled = false;
            boost.Enabled = applyCurve.Enabled = false;
            button.Enabled = true;
            button.Text = useCurves ? "End curves" : "End boost";
            status.Text = "Checking fan limits and automatic mode…";
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                fanControlStop = stop;
                try
                {
                    IProgress<string> progress = new Progress<string>(message =>
                    {
                        if (!status.IsDisposed && !stop.IsCancellationRequested && fanControlStop == stop)
                            status.Text = message;
                    });
                    string result = await Task.Run(() => FanBoostWorker.Start(stop.Token, progress.Report, selectedCurves));
                    if (!status.IsDisposed)
                        status.Text = result;
                }
                catch (Exception ex)
                {
                    if (!status.IsDisposed)
                        status.Text = ex.Message;
                }
                finally
                {
                    fanControlStop = null;
                    readingFans = false;
                    if (!page.IsDisposed)
                    {
                        boost.Text = "Boost fans";
                        applyCurve.Text = "Apply curves";
                        applyCurve.Enabled = boost.Enabled = action.Enabled = details.Enabled = curves.Enabled = true;
                    }
                }
            }
        };
        boost.Click += async delegate { await startControl(boost, false); };
        applyCurve.Click += async delegate { await startControl(applyCurve, true); };
        details.Click += async delegate
        {
            readingFans = true;
            applyCurve.Enabled = boost.Enabled = details.Enabled = action.Enabled = false;
            try
            {
                string report = await Task.Run((Func<string>)CoolingHardware.ReadFanDetails);
                if (!page.IsDisposed)
                    MessageBox.Show(this, report, "Fan details");
            }
            catch (Exception ex)
            {
                if (!page.IsDisposed)
                    MessageBox.Show(this, ex.Message, "Fan details");
            }
            finally
            {
                readingFans = false;
                if (!page.IsDisposed)
                    applyCurve.Enabled = boost.Enabled = details.Enabled = action.Enabled = true;
            }
        };
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowCount++;

        action.Click += async delegate
        {
            if (coolingNeedsAdmin)
            {
                try
                {
                    using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--read-fans")
                    {
                        UseShellExecute = true, Verb = "runas"
                    }))
                    {
                        if (process != null)
                            Close();
                    }
                }
                catch (Win32Exception ex)
                {
                    status.Text = ex.NativeErrorCode == 1223 ? "Administrator prompt canceled." : ex.Message;
                }
                return;
            }

            readingFans = true;
            action.Enabled = details.Enabled = false;
            status.Text = coolingReady ? "Reading both fans…" : "Checking cooling dependencies…";
            try
            {
                IProgress<string> progress = new Progress<string>(message =>
                {
                    if (!status.IsDisposed)
                        status.Text = message;
                });
                CoolingReading reading = await Task.Run(delegate
                {
                    if (!coolingReady)
                        CoolingSetup.Prepare(progress.Report);
                    return CoolingHardware.ReadCooling();
                });
                coolingReady = true;
                lastCoolingReading = reading;
                double[] speeds = reading.Speeds;
                if (samples.Count == 24)
                    samples.RemoveAt(0);
                samples.Add(speeds);
                if (!page.IsDisposed)
                {
                    temperature.Text = TemperatureText();
                    page.Invalidate(true);
                    foreach (Control child in page.Controls)
                        if (child is Panel && child.Tag is int)
                            child.AccessibleDescription = speeds[(int)child.Tag].ToString("N0") + " RPM";
                    status.Text = "Last reading at " + DateTime.Now.ToString("T") + ".";
                }
            }
            catch (Win32Exception ex)
            {
                coolingReady = false;
                lastCoolingReading = null;
                if (!temperature.IsDisposed)
                    temperature.Text = TemperatureText();
                coolingNeedsAdmin = ex.NativeErrorCode == 5;
                if (!status.IsDisposed)
                    status.Text = ex.NativeErrorCode == 1223 ? "PawnIO setup canceled. Retry when ready." : ex.Message;
            }
            catch (Exception ex)
            {
                coolingReady = false;
                lastCoolingReading = null;
                if (!temperature.IsDisposed)
                    temperature.Text = TemperatureText();
                if (!status.IsDisposed)
                    status.Text = ex.Message;
            }
            finally
            {
                readingFans = false;
                if (!action.IsDisposed)
                {
                    action.Text = CoolingActionText();
                    action.Enabled = true;
                    applyCurve.Enabled = boost.Enabled = details.Enabled = coolingReady;
                }
            }
        };
    }

    private string TemperatureText()
    {
        if (lastCoolingReading == null)
            return "CPU temperature  ·  Awaiting reading";
        if (!lastCoolingReading.Temperature.HasValue)
            return "CPU temperature  ·  Sensor unavailable";
        return lastCoolingReading.Sensor + "  ·  " + lastCoolingReading.Temperature.Value.ToString("N1") + " °C";
    }

    private string CoolingActionText()
    {
        return coolingNeedsAdmin ? "Continue as administrator" : coolingReady ? "Refresh readings" : "Set up cooling";
    }

    private void AddFanPlot(TableLayoutPanel page, int fan)
    {
        var row = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 0, 0, 8), Tag = fan };
        row.AccessibleName = "Fan " + (fan + 1);
        row.Paint += delegate(object sender, PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, row.AccessibleName, Font, new Point(12, 12), Muted);
            int count = samples.Count;
            string value = count == 0 ? "— RPM" : samples[count - 1][fan].ToString("N0") + " RPM";
            TextRenderer.DrawText(e.Graphics, value, Font, new Point(12, 41), ForeColor);
            var chart = new Rectangle(125, 16, Math.Max(1, row.Width - 142), row.Height - 32);
            using (var grid = new Pen(Color.FromArgb(79, 70, 64)))
            using (var line = new Pen(fan == 0 ? Accent : Color.FromArgb(148, 211, 187), 2))
            {
                for (int tick = 0; tick <= 3; tick++)
                {
                    int y = chart.Top + tick * chart.Height / 3;
                    e.Graphics.DrawLine(grid, chart.Left, y, chart.Right, y);
                }
                Point previous = Point.Empty;
                for (int sample = 0; sample < count; sample++)
                {
                    int x = chart.Right - 3 - (count - 1 - sample) * chart.Width / 24;
                    int y = chart.Bottom - (int)(samples[sample][fan] / 16383 * chart.Height);
                    var point = new Point(x, y);
                    if (sample == 0)
                        e.Graphics.DrawEllipse(line, x - 2, y - 2, 4, 4);
                    else
                        e.Graphics.DrawLine(line, previous, point);
                    previous = point;
                }
            }
        };
        row.Resize += delegate { row.Invalidate(); };
        AddRow(page, row, 80);
    }

    private void BuildDiagnostics(TableLayoutPanel page)
    {
        var buttons = ButtonRow();
        scan = Action("Scan this PC", true);
        copy = Action("Copy report");
        buttons.Controls.Add(scan);
        buttons.Controls.Add(copy);
        var tools = ButtonRow();
        var trackpad = Action("Trackpad");
        trackpad.Enabled = !preview;
        trackpad.Click += delegate { ShowTrackpadSupport(); };
        tools.Controls.Add(trackpad);
        var startup = Action("Startup Disk");
        startup.Enabled = !preview;
        startup.Click += delegate { ShowStartupDisk(); };
        tools.Controls.Add(startup);
        var audio = Action("Audio");
        audio.Enabled = !preview;
        audio.Click += delegate { ShowAudioTools(); };
        tools.Controls.Add(audio);
        foreach (Button tool in new[] { scan, copy, trackpad, startup, audio })
        {
            tool.MinimumSize = new Size(80, 37);
            tool.Padding = new Padding(1, 0, 1, 0);
            tool.Margin = new Padding(0, 0, 4, 4);
        }
        AddRow(page, buttons, 51);
        AddRow(page, tools, 45);
        report = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, BackColor = Surface, ForeColor = Color.WhiteSmoke,
            Font = new Font("Consolas", 10), BorderStyle = BorderStyle.FixedSingle
        };
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(report, 0, page.RowCount++);
        scan.Click += async delegate
        {
            scanning = true;
            UpdateReport();
            try { lastReport = await Task.Run((Func<string>)BuildReport); }
            catch (Exception ex) { lastReport = "Inventory unavailable. " + ex.Message; }
            scanning = false;
            UpdateReport();
        };
        copy.Click += delegate
        {
            try { Clipboard.SetText(lastReport); }
            catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(this, "Clipboard is busy. Select and copy the report manually.", Text); }
        };
        UpdateReport();
    }

    private void UpdateReport()
    {
        if (report == null || report.IsDisposed || IsDisposed)
            return;
        scan.Enabled = !scanning && !preview;
        copy.Enabled = !scanning && !String.IsNullOrEmpty(lastReport);
        report.Text = scanning ? "Reading Windows device inventory..."
            : lastReport ?? (preview ? "Preview mode. Device inventory is disabled." : "Run a scan to view device and driver details.");
    }

    private string BuildReport()
    {
        const string windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var result = new StringBuilder();
        result.AppendLine("T2 Control hardware report");
        result.AppendLine("Manufacturer: " + manufacturer);
        result.AppendLine("Model: " + model);
        result.AppendLine("Windows: " + ReadRegistry(windows, "EditionID") + " " + ReadRegistry(windows, "DisplayVersion"));
        result.AppendLine("Build: " + ReadRegistry(windows, "CurrentBuild") + "." + ReadRegistry(windows, "UBR"));
        result.AppendLine();
        result.AppendLine("Device | Driver provider | Version | INF | Hardware ID | Device error");
        try
        {
            var devicesById = new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            using (var query = new ManagementObjectSearcher("SELECT PNPDeviceID, Name, HardwareID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE"))
            using (var devices = query.Get())
            {
                foreach (ManagementObject device in devices)
                    using (device)
                    {
                        var id = Convert.ToString(device["PNPDeviceID"]);
                        if (!String.IsNullOrEmpty(id))
                        {
                            var hardwareIds = device["HardwareID"] as string[];
                            devicesById[id] = new[] { Convert.ToString(device["Name"]),
                                hardwareIds == null ? "" : String.Join(", ", hardwareIds),
                                Convert.ToString(device["ConfigManagerErrorCode"]) };
                        }
                    }
            }
            using (var query = new ManagementObjectSearcher("SELECT DeviceID, DeviceName, DriverProviderName, DriverVersion, InfName FROM Win32_PnPSignedDriver"))
            using (var drivers = query.Get())
            {
                foreach (ManagementObject driver in drivers)
                    using (driver)
                    {
                        string[] device;
                        var id = Convert.ToString(driver["DeviceID"]);
                        if (String.IsNullOrEmpty(id) || !devicesById.TryGetValue(id, out device))
                            continue;
                        result.AppendFormat("{0} | {1} | {2} | {3} | {4} | {5}", driver["DeviceName"],
                            driver["DriverProviderName"], driver["DriverVersion"], driver["InfName"], device[1], device[2]);
                        result.AppendLine();
                        devicesById.Remove(id);
                    }
            }
            result.AppendLine();
            result.AppendFormat("Present devices without a matching signed-driver row: {0}", devicesById.Count);
            result.AppendLine();
            foreach (var device in devicesById.Values)
                result.AppendLine(device[0] + " | " + device[1] + " | Device error " + device[2]);
        }
        catch (ManagementException ex) { result.AppendLine("Windows device inventory unavailable: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { result.AppendLine("Windows device inventory unavailable: " + ex.Message); }
        return result.ToString();
    }

    private static string ReadRegistry(string path, string value)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = root.OpenSubKey(path))
            return key == null ? "" : Convert.ToString(key.GetValue(value, ""));
    }

    private static Label LabelFor(string text, int size, Color color)
    {
        return new Label
        {
            Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(size >= 15 ? "Segoe UI Semibold" : "Segoe UI", size),
            ForeColor = color, Margin = Padding.Empty
        };
    }

    private static Button Action(string title, bool primary = false)
    {
        var button = new Button
        {
            Text = title, AutoSize = true, MinimumSize = new Size(93, 38), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Surface, ForeColor = primary ? Background : Color.WhiteSmoke,
            Padding = new Padding(9, 0, 9, 0), Margin = new Padding(0, 0, 8, 6)
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(115, 97, 85);
        return button;
    }

    private static FlowLayoutPanel ButtonRow()
    {
        return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    }

    private static void AddRow(TableLayoutPanel layout, Control child, int height)
    {
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.Controls.Add(child, 0, layout.RowCount++);
    }
}



