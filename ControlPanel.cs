using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed partial class ControlPanel : Form
{
    // Colors used by the older dialogs (Audio, Startup Disk, Trackpad), mapped onto the new theme.
    private static readonly Color Background = Theme.Window;
    private static readonly Color Surface = Theme.Tile;
    private static readonly Color Accent = Theme.Accent;
    private static readonly Color Muted = Theme.Muted;
    static ControlPanel() { Theme.EnableDpiAwareness(); EmbeddedDependencies.Register(); }

    private const int Margin_ = 24;
    private const int ContentWidth = 632;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "T2 Control";

    // Power modes write the "maximum processor state" of the active Windows power plan
    // (plugged in, on battery). 99 % or lower keeps Turbo Boost off.
    private static readonly string[] ModeNames = { "Silent", "Balanced", "Performance", "Turbo", "Custom" };
    private static readonly uint[][] ModeLimits =
    {
        new uint[] { 60, 50 }, new uint[] { 99, 99 }, new uint[] { 100, 99 }, new uint[] { 100, 100 }
    };
    private static readonly string[] FanModeNames = { "Auto", "Boost", "Curve" };
    private static readonly string[] TouchBarLevels = { "Off", "Dim", "Full" };

    private readonly string manufacturer = ReadRegistry(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer");
    private readonly string model = ReadRegistry(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
    private readonly bool preview;
    private readonly bool coolingSupported;
    private NotifyIcon trayIcon;
    private bool readingFans;
    private bool autoRefreshCooling = true;
    private System.Threading.CancellationTokenSource fanControlStop;
    private bool coolingReady;
    private CoolingReading lastCoolingReading;
    private bool coolingNeedsAdmin;
    private bool closeAfterFanStop;
    private int fanMode;
    private int pendingFanMode = -1;
    private ProcessorPower power;
    private readonly int[][] fanCurves = { DefaultCurve(), DefaultCurve() };
    private static readonly string FanCurvesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "FanCurves.txt");

    private Header powerHeader, fanHeader, cpuHeader, batteryHeader;
    private readonly Tile[] modeTiles = new Tile[5];
    private readonly Tile[] fanTiles = new Tile[3];
    private Caption fanStatus, cpuValue, touchValue, batteryDetail, status;
    private FlatButton coolingButton;
    private Slider cpuSlider, touchSlider;
    private Check autoRefresh, startOnLogin;
    private Timer refreshTimer;

    internal static int[] DefaultCurve()
    {
        return new[] { 20, 25, 35, 50, 65, 80, 90, 100 };
    }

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
                panel.Shown += delegate { panel.ShowTouchBarCustomizer(); };
            if (Array.IndexOf(args, "--fans-power") >= 0)
                panel.Shown += delegate { panel.ShowFansAndPower(); };
            if (Array.IndexOf(args, "--tools") >= 0)
                panel.Shown += delegate { panel.ShowTools(); };
            if (Array.IndexOf(args, "--trackpad") >= 0 && !panel.preview)
                panel.Shown += delegate { panel.ShowTrackpadSupport(); };
            if (Array.IndexOf(args, "--audio") >= 0 && !panel.preview)
                panel.Shown += delegate { panel.ShowAudioTools(); };
            if (Array.IndexOf(args, "--read-fans") >= 0)
                panel.Shown += async delegate { await panel.RefreshCooling(true); };
            if (Array.IndexOf(args, "--startup-disk") >= 0 && !panel.preview)
                panel.Shown += delegate { panel.ShowStartupDisk(); panel.Close(); };
            if (Array.IndexOf(args, "--charge-limit") >= 0 && !panel.preview)
                panel.Shown += async delegate { await panel.ShowChargeLimit(); panel.Close(); };
            if (Array.IndexOf(args, "--tray") >= 0 && !panel.preview)
                panel.WindowState = FormWindowState.Minimized;
            Application.Run(panel);
        }
    }

    private ControlPanel(bool preview)
    {
        this.preview = preview;
        coolingSupported = String.Equals(manufacturer, "Apple Inc.", StringComparison.OrdinalIgnoreCase)
            && String.Equals(model, "MacBookPro15,2", StringComparison.OrdinalIgnoreCase);
        Text = "T2 Control — " + FriendlyModel(model);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        Theme.DarkTitle(this);
        LoadFanCurves();

        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Window };
        int contentHeight = BuildMain(body);
        Controls.Add(body);
        ClientSize = new Size(ContentWidth + 2 * Margin_, contentHeight);
        Theme.ScaleForm(this);
        int available = Screen.PrimaryScreen.WorkingArea.Height - Theme.Si(50);
        if (ClientSize.Height > available)
            ClientSize = new Size(ClientSize.Width + SystemInformation.VerticalScrollBarWidth, available);
        if (!preview)
            SetUpTray();
        Shown += async delegate { await InitialLoad(); };
    }

    private static string FriendlyModel(string id)
    {
        if (String.IsNullOrEmpty(id))
            return "Mac (T2)";
        foreach (string[] pair in new[] { new[] { "MacBookPro", "MacBook Pro " }, new[] { "MacBookAir", "MacBook Air " },
            new[] { "Macmini", "Mac mini " }, new[] { "iMacPro", "iMac Pro " }, new[] { "MacPro", "Mac Pro " } })
            if (id.StartsWith(pair[0], StringComparison.Ordinal))
                return pair[1] + id.Substring(pair[0].Length) + " (T2)";
        return id;
    }

    // ───────────────────────────── Layout ─────────────────────────────

    private static T Place<T>(Control parent, T child, int x, int y, int w, int h) where T : Control
    {
        child.SetBounds(x, y, w, h);
        parent.Controls.Add(child);
        return child;
    }

    private static int Divider(Control parent, int y)
    {
        Place(parent, new Panel { BackColor = Theme.Divider }, Margin_, y, ContentWidth, 1);
        return y + 14;
    }

    private int BuildMain(Panel body)
    {
        const int M = Margin_, W = ContentWidth;
        int y = 18;

        // Power mode
        powerHeader = Place(body, new Header("", "Power Mode: —"), M, y, W, 30);
        y += 40;
        string[] modeGlyphs = { "", "", "", "", "" };
        for (int i = 0; i < modeTiles.Length; i++)
        {
            int mode = i;
            int x = M + i * (W + 10) / 5;
            modeTiles[i] = Place(body, new Tile(modeGlyphs[i], ModeNames[i]), x, y, (W + 10) / 5 - 10, 88);
            modeTiles[i].Click += async delegate { await SelectPowerMode(mode); };
        }
        y += 88 + 22;

        // Fans
        fanHeader = Place(body, new Header("", "Fan Mode: Auto"), M, y, W, 30);
        y += 40;
        string[] fanGlyphs = { "", "", "" };
        for (int i = 0; i < fanTiles.Length; i++)
        {
            int mode = i;
            int x = M + i * (W + 10) / 3;
            fanTiles[i] = Place(body, new Tile(fanGlyphs[i], FanModeNames[i]), x, y, (W + 10) / 3 - 10, 80);
            fanTiles[i].Click += async delegate { await SelectFanMode(mode); };
        }
        fanTiles[0].Selected = true;
        y += 80 + 10;
        fanStatus = Place(body, new Caption("", 10, Theme.Muted), M, y, W - 262, 36);
        coolingButton = Place(body, new FlatButton("", "Set up cooling"), M + W - 254, y, 140, 36);
        coolingButton.Click += async delegate { await CoolingButtonClicked(); };
        var curves = Place(body, new FlatButton("", "Curves"), M + W - 106, y, 106, 36);
        curves.Click += delegate { ShowFansAndPower(); };
        y += 36 + 16;
        y = Divider(body, y);

        // CPU limit
        cpuHeader = Place(body, new Header("", "CPU Power Limit"), M, y, W, 30);
        y += 38;
        cpuSlider = Place(body, new Slider { Minimum = 5, Maximum = 100, Value = 100, AccessibleName = "Maximum processor state" }, M - 4, y, W - 70, 28);
        cpuValue = Place(body, new Caption("— %", 12), M + W - 62, y - 2, 62, 32);
        cpuValue.TextAlign = ContentAlignment.MiddleRight;
        cpuSlider.ValueChanged += delegate { cpuValue.Text = cpuSlider.Value + " %"; };
        cpuSlider.Committed += async delegate { await ApplyCpuSlider(); };
        y += 32;
        Place(body, new Caption("Maximum processor state for the current power source. 99 % or lower turns Turbo Boost off.", 9.5f, Theme.Muted), M, y, W, 24);
        y += 24 + 12;
        y = Divider(body, y);

        // Touch Bar
        Place(body, new Header("", "Touch Bar"), M, y, W, 30);
        y += 36;
        touchValue = Place(body, new Caption("Brightness: —", 10.5f), M, y, 300, 26);
        var customize = Place(body, new FlatButton("", "Customize"), M + W - 186, y + 6, 186, 42);
        customize.Click += delegate { ShowTouchBarCustomizer(); };
        touchSlider = Place(body, new Slider { Minimum = 0, Maximum = 2, Step = 1, Value = 2, AccessibleName = "Touch Bar brightness" }, M - 4, y + 28, W - 230, 30);
        touchSlider.ValueChanged += delegate { touchValue.Text = "Brightness: " + TouchBarLevels[touchSlider.Value]; };
        touchSlider.Committed += async delegate { await ApplyTouchBarBrightness(); };
        y += 66 + 10;
        y = Divider(body, y);

        // Battery
        batteryHeader = Place(body, new Header("", "Battery"), M, y, W, 30);
        y += 36;
        batteryDetail = Place(body, new Caption("Reading battery health…", 10.5f, Theme.Muted), M, y, W - 200, 36);
        var limit = Place(body, new FlatButton("", "Charge limit"), M + W - 186, y, 186, 36);
        limit.Enabled = !preview && coolingSupported;
        limit.Click += async delegate
        {
            limit.Enabled = false;
            try { await ShowChargeLimit(); }
            finally { if (!limit.IsDisposed) limit.Enabled = true; }
        };
        y += 36 + 14;
        y = Divider(body, y);

        // Other
        Place(body, new Header("", "Other"), M, y, W, 30);
        y += 36;
        autoRefresh = Place(body, new Check("Auto-refresh fan readings"), M, y, W, 30);
        autoRefresh.Checked = autoRefreshCooling;
        autoRefresh.CheckedChanged += delegate { autoRefreshCooling = autoRefresh.Checked; };
        y += 34;
        startOnLogin = Place(body, new Check("Start T2 Control on login"), M, y, W, 30);
        startOnLogin.Checked = StartsOnLogin();
        startOnLogin.Enabled = !preview;
        startOnLogin.CheckedChanged += delegate { SetStartOnLogin(startOnLogin.Checked); };
        y += 36;
        status = Place(body, new Caption("", 10, Theme.Muted), M, y, W, 40);
        status.TextAlign = ContentAlignment.TopLeft;
        y += 44;

        // Footer
        string[] glyphs = { "", "", "" };
        string[] names = { "About", "Tools", "Quit" };
        var footer = new FlatButton[3];
        for (int i = 0; i < 3; i++)
            footer[i] = Place(body, new FlatButton(glyphs[i], names[i]), M + i * (W + 12) / 3, y, (W + 12) / 3 - 12, 44);
        footer[0].Click += delegate { ShowAbout(); };
        footer[1].Click += delegate { ShowTools(); };
        footer[2].Click += delegate { Close(); };
        y += 44 + 20;

        refreshTimer = new Timer { Interval = 3000 };
        refreshTimer.Tick += async delegate
        {
            if (autoRefreshCooling && Visible && coolingReady && !readingFans && fanControlStop == null)
                await RefreshCooling(false);
        };
        return y;
    }

    private async Task InitialLoad()
    {
        if (preview)
        {
            status.Text = "Preview mode. Hardware access is disabled.";
            fanStatus.Text = "Fan readings are disabled in preview.";
            coolingButton.Enabled = false;
            UpdatePowerUi();
            batteryDetail.Text = "Battery readings are disabled in preview.";
            return;
        }
        ReadPower();
        UpdateCoolingUi();
        refreshTimer.Start();
        var battery = UpdateBattery();
        var touch = ReadTouchBarBrightness();
        StartTouchBar();
        if (coolingSupported && !coolingReady && !readingFans && CoolingHardware.FindModule() != null && !CoolingHardware.DriverMissing())
            await RefreshCooling(false);
        await battery;
        await touch;
    }

    // ───────────────────────────── Power ─────────────────────────────

    private void ReadPower()
    {
        try { power = ProcessorPower.Read(); }
        catch (Exception ex)
        {
            power = null;
            status.Text = "CPU limits unavailable. " + ex.Message;
        }
        UpdatePowerUi();
    }

    private bool OnBattery { get { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; } }

    private int CurrentPowerMode()
    {
        if (power == null)
            return -1;
        for (int i = 0; i < ModeLimits.Length; i++)
            if (power.Ac == ModeLimits[i][0] && power.Dc == ModeLimits[i][1])
                return i;
        return 4;
    }

    private void UpdatePowerUi()
    {
        int mode = CurrentPowerMode();
        powerHeader.Text = "Power Mode: " + (mode < 0 ? "—" : ModeNames[mode]);
        for (int i = 0; i < modeTiles.Length; i++)
        {
            modeTiles[i].Selected = i == mode;
            modeTiles[i].Enabled = power != null || i == 4 || preview;
        }
        cpuSlider.Enabled = power != null;
        if (power != null)
        {
            cpuSlider.Value = (int)Math.Max(5, OnBattery ? power.Dc : power.Ac);
            cpuValue.Text = cpuSlider.Value + " %";
            cpuHeader.SetDetail("Plugged in: " + power.Ac + " %     Battery: " + power.Dc + " %");
        }
        else
            cpuHeader.SetDetail("");
    }

    internal bool ApplyProcessorLimits(uint ac, uint dc, out string message)
    {
        message = null;
        try
        {
            if (power == null)
                power = ProcessorPower.Read();
            try { power = power.Change(ac, dc); }
            catch (InvalidOperationException)
            {
                // The plan changed outside T2 Control; read it again and retry once.
                power = ProcessorPower.Read();
                power = power.Change(ac, dc);
            }
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            try { power = ProcessorPower.Read(); }
            catch (Exception) { }
            return false;
        }
        finally { UpdatePowerUi(); }
    }

    private async Task SelectPowerMode(int mode)
    {
        if (mode == 4)
        {
            ShowFansAndPower();
            return;
        }
        if (preview)
        {
            for (int i = 0; i < modeTiles.Length; i++) modeTiles[i].Selected = i == mode;
            powerHeader.Text = "Power Mode: " + ModeNames[mode];
            return;
        }
        string error;
        if (!ApplyProcessorLimits(ModeLimits[mode][0], ModeLimits[mode][1], out error))
        {
            status.Text = error;
            return;
        }
        status.Text = ModeNames[mode] + " applied: CPU max " + power.Ac + " % plugged in, " + power.Dc + " % on battery.";
        if (mode == 3 && coolingReady && fanMode != 1)
            await SelectFanMode(1);
        else if (mode == 0 && fanMode == 1)
            await SelectFanMode(0);
    }

    private Task ApplyCpuSlider()
    {
        if (preview || power == null)
            return Task.FromResult(0);
        uint value = (uint)cpuSlider.Value;
        uint ac = OnBattery ? power.Ac : value;
        uint dc = OnBattery ? value : power.Dc;
        string error;
        status.Text = ApplyProcessorLimits(ac, dc, out error)
            ? "CPU max state set to " + value + " % " + (OnBattery ? "on battery." : "when plugged in.") : error;
        return Task.FromResult(0);
    }

    // ───────────────────────────── Fans ─────────────────────────────

    private string CoolingActionText()
    {
        return coolingNeedsAdmin ? "Run as admin" : coolingReady ? "Refresh" : "Set up cooling";
    }

    private void UpdateCoolingUi()
    {
        fanHeader.Text = "Fan Mode: " + FanModeNames[fanMode];
        for (int i = 0; i < fanTiles.Length; i++)
            fanTiles[i].Selected = i == fanMode;
        coolingButton.Text = CoolingActionText();
        coolingButton.Enabled = coolingSupported && !preview && !readingFans;
        if (lastCoolingReading != null)
        {
            double[] s = lastCoolingReading.Speeds;
            fanHeader.SetDetail("Fan 1: " + s[0].ToString("N0") + " RPM     Fan 2: " + s[1].ToString("N0") + " RPM");
            powerHeader.SetDetail(lastCoolingReading.Temperature.HasValue
                ? "CPU: " + lastCoolingReading.Temperature.Value.ToString("N0") + " °C     Fans: " + ((s[0] + s[1]) / 2).ToString("N0") + " RPM"
                : "Fans: " + ((s[0] + s[1]) / 2).ToString("N0") + " RPM");
        }
        else
        {
            fanHeader.SetDetail("Fan 1: — RPM     Fan 2: — RPM");
            powerHeader.SetDetail("CPU: — °C");
        }
        if (String.IsNullOrEmpty(fanStatus.Text))
            fanStatus.Text = !coolingSupported ? "Fan control requires a MacBookPro15,2."
                : coolingReady ? "Reading fans." : "Set up cooling to read and control the fans.";
    }

    private async Task CoolingButtonClicked()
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
                fanStatus.Text = ex.NativeErrorCode == 1223 ? "Administrator prompt canceled." : ex.Message;
            }
            return;
        }
        await RefreshCooling(true);
    }

    private async Task RefreshCooling(bool allowSetup)
    {
        if (readingFans || preview || !coolingSupported)
            return;
        readingFans = true;
        coolingButton.Enabled = false;
        if (allowSetup || !coolingReady)
            fanStatus.Text = coolingReady ? "Reading both fans…" : "Checking cooling dependencies…";
        bool setup = allowSetup;
        try
        {
            IProgress<string> progress = new Progress<string>(message => { if (!fanStatus.IsDisposed) fanStatus.Text = message; });
            CoolingReading reading = await Task.Run(delegate
            {
                if (!coolingReady && setup)
                    CoolingSetup.Prepare(progress.Report);
                return CoolingHardware.ReadCooling();
            });
            coolingReady = true;
            coolingNeedsAdmin = false;
            lastCoolingReading = reading;
            fanStatus.Text = "Last reading at " + DateTime.Now.ToString("T") + ".";
        }
        catch (Win32Exception ex)
        {
            coolingReady = false;
            lastCoolingReading = null;
            coolingNeedsAdmin = ex.NativeErrorCode == 5;
            fanStatus.Text = ex.NativeErrorCode == 1223 ? "PawnIO setup canceled. Retry when ready."
                : coolingNeedsAdmin ? "Reading the fans needs administrator access." : ex.Message;
        }
        catch (Exception ex)
        {
            coolingReady = false;
            lastCoolingReading = null;
            fanStatus.Text = ex.Message;
        }
        finally
        {
            readingFans = false;
            if (!IsDisposed)
                UpdateCoolingUi();
        }
    }

    private async Task SelectFanMode(int mode)
    {
        if (preview)
        {
            fanMode = mode;
            UpdateCoolingUi();
            return;
        }
        if (mode == fanMode && (mode == 0 || fanControlStop != null))
            return;
        if (fanControlStop != null)
        {
            pendingFanMode = mode;
            fanControlStop.Cancel();
            fanStatus.Text = "Restoring automatic control…";
            return;
        }
        if (mode == 0)
        {
            fanMode = 0;
            UpdateCoolingUi();
            return;
        }
        if (!coolingReady || readingFans)
        {
            fanStatus.Text = coolingSupported ? "Set up cooling before switching fan modes." : "Fan control requires a MacBookPro15,2.";
            return;
        }
        await RunFanControl(mode == 2);
    }

    internal async Task RunFanControl(bool useCurves)
    {
        int[][] selectedCurves = null;
        if (useCurves)
        {
            try { CoolingHardware.ValidateCurves(fanCurves); }
            catch (ArgumentException ex)
            {
                fanStatus.Text = ex.Message;
                return;
            }
            selectedCurves = new[] { (int[])fanCurves[0].Clone(), (int[])fanCurves[1].Clone() };
        }

        readingFans = true;
        fanMode = useCurves ? 2 : 1;
        UpdateCoolingUi();
        fanStatus.Text = "Checking fan limits and automatic mode…";
        using (var stop = new System.Threading.CancellationTokenSource())
        {
            fanControlStop = stop;
            try
            {
                IProgress<string> progress = new Progress<string>(message =>
                {
                    if (!fanStatus.IsDisposed && !stop.IsCancellationRequested && fanControlStop == stop)
                        fanStatus.Text = message;
                });
                string result = await Task.Run(() => FanBoostWorker.Start(stop.Token, progress.Report, selectedCurves));
                if (!fanStatus.IsDisposed)
                    fanStatus.Text = result;
            }
            catch (Exception ex)
            {
                if (!fanStatus.IsDisposed)
                    fanStatus.Text = ex.Message;
            }
            finally
            {
                fanControlStop = null;
                readingFans = false;
                fanMode = 0;
            }
        }
        if (closeAfterFanStop)
        {
            Close();
            return;
        }
        if (!IsDisposed)
            UpdateCoolingUi();
        int next = pendingFanMode;
        pendingFanMode = -1;
        if (next > 0 && !IsDisposed)
            await SelectFanMode(next);
    }

    private void LoadFanCurves()
    {
        try
        {
            if (!File.Exists(FanCurvesPath)) return;
            string[] parts = File.ReadAllText(FanCurvesPath).Split(new[] { ' ', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 16) return;
            var loaded = new[] { new int[8], new int[8] };
            for (int i = 0; i < 16; i++)
                loaded[i / 8][i % 8] = Int32.Parse(parts[i], CultureInfo.InvariantCulture);
            CoolingHardware.ValidateCurves(loaded);
            fanCurves[0] = loaded[0];
            fanCurves[1] = loaded[1];
        }
        catch (Exception) { }
    }

    internal void SaveFanCurves()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FanCurvesPath));
            var text = new StringBuilder();
            foreach (int[] curve in fanCurves)
                text.AppendLine(String.Join(" ", Array.ConvertAll(curve, v => v.ToString(CultureInfo.InvariantCulture))));
            File.WriteAllText(FanCurvesPath, text.ToString());
        }
        catch (Exception) { }
    }

    // ───────────────────────────── Touch Bar brightness ─────────────────────────────

    private async Task ReadTouchBarBrightness()
    {
        try
        {
            TouchBarBacklightMode mode = await Task.Run(delegate
            {
                using (var backlight = TouchBarBacklight.Open())
                    return backlight.ReadMode();
            });
            if (touchSlider.IsDisposed) return;
            touchSlider.Value = mode == TouchBarBacklightMode.Off ? 0 : mode == TouchBarBacklightMode.Full ? 2 : 1;
            touchValue.Text = "Brightness: " + TouchBarLevels[touchSlider.Value];
        }
        catch (Exception)
        {
            if (!touchValue.IsDisposed)
                touchValue.Text = "Brightness: unavailable";
            touchSlider.Enabled = false;
        }
    }

    private async Task ApplyTouchBarBrightness()
    {
        if (preview) return;
        var mode = new[] { TouchBarBacklightMode.Off, TouchBarBacklightMode.Dim, TouchBarBacklightMode.Full }[touchSlider.Value];
        touchSlider.Enabled = false;
        try
        {
            await Task.Run(delegate
            {
                using (var backlight = TouchBarBacklight.Open())
                    backlight.SetMode(mode);
            });
            status.Text = "Touch Bar brightness set to " + TouchBarLevels[touchSlider.Value].ToLowerInvariant() + ".";
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { if (!touchSlider.IsDisposed) touchSlider.Enabled = true; }
    }

    // ───────────────────────────── Battery ─────────────────────────────

    private async Task UpdateBattery()
    {
        batteryHeader.SetDetail(ReadBatteryStatus());
        try
        {
            string report = await Task.Run((Func<string>)ReadBatteryHealth);
            string health = null, cycles = null;
            foreach (string line in report.Split('\n'))
            {
                string l = line.Trim();
                if (health == null && l.StartsWith("Health estimate: ", StringComparison.Ordinal)) health = l.Substring(17);
                if (cycles == null && l.StartsWith("Charge cycles: ", StringComparison.Ordinal)) cycles = l.Substring(15);
            }
            if (!batteryDetail.IsDisposed)
                batteryDetail.Text = health == null ? report : "Health: " + health + "     Cycles: " + cycles;
        }
        catch (Exception ex)
        {
            if (!batteryDetail.IsDisposed)
                batteryDetail.Text = "Battery health unavailable. " + ex.Message;
        }
    }

    // ───────────────────────────── Startup, tray, about ─────────────────────────────

    private static bool StartsOnLogin()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && key.GetValue(RunValue) != null;
    }

    private void SetStartOnLogin(bool enabled)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue(RunValue, "\"" + Application.ExecutablePath + "\" --tray");
                else
                    key.DeleteValue(RunValue, false);
            }
            status.Text = enabled ? "T2 Control will start in the tray when you sign in." : "T2 Control will no longer start on login.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void ShowAbout()
    {
        MessageBox.Show(this,
            "T2 Control\n\nPower modes, fan control, Touch Bar and battery tools for Intel Macs with the Apple T2 chip running Windows.\n\n"
            + "Model: " + (String.IsNullOrEmpty(model) ? "Unknown" : model) + "\nManufacturer: " + manufacturer
            + "\n\nIncludes HidSharp, NAudio, PawnIO modules and code adapted from DFRContentHost and BootCampPerformanceControl. See the bundled licenses.",
            "About T2 Control", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void SetUpTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open T2 Control", null, delegate { OpenFromTray(); });
        menu.Items.Add("Exit", null, delegate { Close(); });
        trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application, Text = "T2 Control", ContextMenuStrip = menu, Visible = true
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
            closeAfterFanStop = true;
            fanControlStop.Cancel();
            fanStatus.Text = "Restoring automatic fan control before quitting…";
            e.Cancel = true;
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int PowerBroadcast = 0x0218;
        const int Suspend = 0x0004;
        const int PowerStatusChange = 0x000A;
        const int ResumeAutomatic = 0x0012;
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == ResumeAutomatic)
            ResumeTouchBar();
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == Suspend && fanControlStop != null)
            fanControlStop.Cancel();
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == PowerStatusChange && batteryHeader != null)
        {
            batteryHeader.SetDetail(ReadBatteryStatus());
            UpdatePowerUi();
        }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopTouchBar();
            if (refreshTimer != null)
                refreshTimer.Dispose();
        }
        if (disposing && trayIcon != null)
        {
            trayIcon.Visible = false;
            trayIcon.ContextMenuStrip.Dispose();
            trayIcon.Dispose();
            trayIcon = null;
        }
        base.Dispose(disposing);
    }

    // ───────────────────────────── Tools (diagnostics) ─────────────────────────────

    private void ShowTools()
    {
        using (Form dialog = Theme.NewWindow("T2 Control — Tools", 760, 520))
        {
            const int M = 20, W = 720;
            Place(dialog, new Header("", "Diagnostics"), M, 16, W, 30);
            string[] names = { "Scan this PC", "Copy report", "Fan details", "Trackpad", "Startup Disk", "Audio" };
            string[] glyphs = { "\uE721", "\uE8C8", "\uE9CA", "\uEFA5", "\uE7F8", "\uE767" };
            var buttons = new FlatButton[names.Length];
            for (int i = 0; i < names.Length; i++)
                buttons[i] = Place(dialog, new FlatButton(glyphs[i], names[i], i == 0), M + i * (W + 8) / names.Length, 56, (W + 8) / names.Length - 8, 40);
            var report = Place(dialog, new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                BackColor = Theme.Card, ForeColor = Theme.Text, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.FixedSingle
            }, M, 110, W, 390);
            string last = null;
            buttons[1].Enabled = false;
            foreach (int i in new[] { 0, 3, 4, 5 })
                buttons[i].Enabled = !preview;
            report.Text = preview ? "Preview mode. Device inventory is disabled." : "Run a scan to view device and driver details.";
            buttons[0].Click += async delegate
            {
                buttons[0].Enabled = buttons[1].Enabled = false;
                report.Text = "Reading Windows device inventory...";
                try { last = await Task.Run((Func<string>)BuildReport); }
                catch (Exception ex) { last = "Inventory unavailable. " + ex.Message; }
                if (report.IsDisposed) return;
                report.Text = last;
                buttons[0].Enabled = buttons[1].Enabled = true;
            };
            buttons[1].Click += delegate
            {
                try { Clipboard.SetText(last); }
                catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(dialog, "Clipboard is busy. Select and copy the report manually.", Text); }
            };
            buttons[2].Enabled = coolingReady && !readingFans && !preview;
            buttons[2].Click += async delegate
            {
                buttons[2].Enabled = false;
                readingFans = true;
                try { report.Text = (await Task.Run((Func<string>)CoolingHardware.ReadFanDetails)).Replace("\n", "\r\n").Replace("\r\r", "\r"); }
                catch (Exception ex) { if (!report.IsDisposed) report.Text = "Fan details unavailable. " + ex.Message; }
                finally { readingFans = false; if (!buttons[2].IsDisposed) buttons[2].Enabled = true; }
            };
            buttons[3].Click += delegate { ShowTrackpadSupport(); };
            buttons[4].Click += delegate { ShowStartupDisk(); };
            buttons[5].Click += delegate { ShowAudioTools(); };
            Theme.ShowScaled(dialog, this);
        }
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

    // ───────── Helpers still used by the Audio, Startup Disk and Trackpad dialogs ─────────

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
            Text = title, AutoSize = true, MinimumSize = new Size(Theme.Si(93), Theme.Si(38)), FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Tile, ForeColor = Theme.Text,
            Padding = new Padding(Theme.Si(9), 0, Theme.Si(9), 0), Margin = new Padding(0, 0, Theme.Si(8), Theme.Si(6))
        };
        button.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
        button.FlatAppearance.BorderSize = primary ? 2 : 1;
        button.FlatAppearance.MouseOverBackColor = Theme.TileHover;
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
