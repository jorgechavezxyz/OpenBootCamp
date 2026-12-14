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

    private const int Margin_ = 16;
    private const int ContentWidth = 372;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "openbootcamp";

    // Power modes write the "maximum processor state" of the active Windows power plan
    // (plugged in, on battery). 99 % or lower keeps Turbo Boost off.
    private static readonly string[] ModeNames = { "Silent", "Balanced", "Performance", "Turbo", "Custom" };
    private static readonly uint[][] ModeLimits =
    {
        new uint[] { 60, 50 }, new uint[] { 99, 99 }, new uint[] { 100, 99 }, new uint[] { 100, 100 }
    };
    private static readonly string[] FanModeNames = { "Auto", "Max", "Curve" };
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
    private bool closeAfterFanStop, refreshStarted;
    private int fanMode;
    private int pendingFanMode = -1;
    private ProcessorPower power;
    private readonly int[][] fanCurves = { DefaultCurve(), DefaultCurve() };
    private static readonly string FanCurvesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "FanCurves.txt");

    private Header powerHeader, fanHeader, cpuHeader, batteryHeader;
    private readonly Tile[] modeTiles = new Tile[4];
    private readonly Tile[] fanTiles = new Tile[3];
    private Caption fanStatus, cpuValue, touchValue, batteryDetail, status;
    private FlatButton coolingButton;
    private Slider cpuSlider, touchSlider;
    private Timer refreshTimer;

    internal static int[] DefaultCurve()
    {
        return new[] { 20, 25, 35, 50, 65, 80, 90, 100 };
    }

    // The user and SYSTEM get full access, with a medium integrity label, so a normal launch can still
    // reach these objects when an elevated ('Run as admin') copy created them.
    private static string SharedSddl()
    {
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        return "D:(A;;GA;;;" + user + ")(A;;GA;;;SY)S:(ML;;NW;;;ME)";
    }

    private static System.Threading.EventWaitHandle SharedEvent(string name)
    {
        bool created;
        var security = new System.Security.AccessControl.EventWaitHandleSecurity();
        try { security.SetSecurityDescriptorSddlForm(SharedSddl()); }
        catch (Exception) { return new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, name); }
        try { return new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, name, out created, security); }
        catch (UnauthorizedAccessException) { throw; }
        catch (Exception) { return new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, name); }
    }

    private const string InstanceName = @"Local\openbootcamp.ui";
    private const string ShowEventName = @"Local\openbootcamp.show";
    private System.Threading.EventWaitHandle showEvent;
    private System.Threading.RegisteredWaitHandle showWait;
    private System.Threading.EventWaitHandle toggleEvent;
    private System.Threading.RegisteredWaitHandle toggleWait;

    // The Touch Bar turtle: open the window, or tuck it back into the tray.
    private void ToggleWindow()
    {
        if (Visible && WindowState != FormWindowState.Minimized) Hide();
        else OpenFromTray();
    }

    // Lets a second launch bring this window up.
    private void ListenForShow()
    {
        if (preview) return;
        try
        {
            showEvent = SharedEvent(ShowEventName);
            showWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(showEvent, delegate
            {
                try { BeginInvoke((Action)OpenFromTray); } catch (InvalidOperationException) { }
            }, null, -1, false);
            toggleEvent = SharedEvent(@"Local\openbootcamp.toggle");
            toggleWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(toggleEvent, delegate
            {
                try { BeginInvoke((Action)ToggleWindow); } catch (InvalidOperationException) { }
            }, null, -1, false);
        }
        catch (Exception) { }
    }

    private static bool HelperMode;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--fan-boost-worker")
        {
            Environment.ExitCode = FanBoostWorker.Run(args);
            return;
        }
        if (args.Length > 1 && args[0] == "--speaker-setup")
        {
            Environment.ExitCode = SpeakerSetup.RunElevated(args[1]);
            return;
        }
        if (args.Length > 2 && args[0] == "--speaker-config")
        {
            Console.Write(SpeakerTuning.Convert(System.IO.File.ReadAllText(args[1]), args[2], args.Length > 3 ? args[3] : null));
            return;
        }
        if (args.Length > 1 && args[0] == "--render-touch-bar")
        {
            Environment.ExitCode = TouchBarSnapshot.Run(args);
            return;
        }
        if (args.Length > 1 && args[0] == "--service-log")
        {
            try { Environment.ExitCode = Probes.CopyServiceLog(args[1]); } catch (Exception) { Environment.ExitCode = 1; }
            return;
        }
        if (args.Length > 1 && args[0] == "--boot-entries")
        {
            try { Environment.ExitCode = MacBoot.WriteEntries(args[1]); } catch (Exception) { Environment.ExitCode = 1; }
            return;
        }
        if (args.Length > 1 && args[0] == "--startup-disk-set")
        {
            Environment.ExitCode = MacBoot.RunElevated(args[1], args.Length > 2 ? args[2] : null, true);
            return;
        }
        if (args.Length > 0 && args[0] == "--startup-disk-windows")
        {
            Environment.ExitCode = MacBoot.RestoreDefault(Array.IndexOf(args, "--quiet") >= 0);
            return;
        }
        if (args.Length > 1 && args[0] == "--throttlestop")
        {
            Environment.ExitCode = ThrottleStopAddon.RunElevated(args);
            return;
        }
        if (args.Length > 0 && args[0] == "--restart-macos")
        {
            Environment.ExitCode = MacBoot.RunElevated(args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null);
            return;
        }
        if (args.Length > 0 && args[0] == "--touch-bar-service")
        {
            System.ServiceProcess.ServiceBase.Run(new TouchBarService());
            return;
        }
        if (args.Length > 0 && (args[0] == "--touch-bar-setup" || args[0] == "--touch-bar-restore" || args[0] == "--touch-bar-fn-setup" || args[0] == "--touch-bar-service-setup"))
        {
            Environment.ExitCode = TouchBarDriverSetup.RunElevated(args[0] == "--touch-bar-setup" ? "install" : args[0] == "--touch-bar-fn-setup" ? "fn" : args[0] == "--touch-bar-service-setup" ? "service" : "restore");
            return;
        }
        if (args.Length > 0 && args[0] == "--touch-bar-repair-test")
        {
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "T2Control-TouchBarRepairTest.log"), TouchBarInboxSetup.RepairTest()); Environment.ExitCode = 0; }
            catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "T2Control-TouchBarRepairTest.log"), ex.ToString()); Environment.ExitCode = 1; }
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool preview = Array.IndexOf(args, "--preview") >= 0;
        // Elevated one-window helpers run beside the normal app: no single-instance handover, no tray.
        HelperMode = Array.IndexOf(args, "--startup-disk") >= 0 || Array.IndexOf(args, "--charge-limit") >= 0;
        // Log instead of showing WinForms' crash dialog for an unexpected error in a handler.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => TouchBarLog.Write("Unhandled UI error: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => TouchBarLog.Write("Unhandled error: " + e.ExceptionObject);
        System.Threading.Mutex instance = null;
        if (!preview && !HelperMode)
        {
            // One openbootcamp per session: a second launch just opens the running one.
            bool created = false;
            try
            {
                var security = new System.Security.AccessControl.MutexSecurity();
                try { security.SetSecurityDescriptorSddlForm(SharedSddl()); } catch (Exception) { security = null; }
                instance = null;
                if (security != null)
                    try { instance = new System.Threading.Mutex(true, InstanceName, out created, security); }
                    catch (UnauthorizedAccessException) { throw; }
                    catch (Exception) { instance = null; }   // label not accepted: plain mutex below
                if (instance == null) instance = new System.Threading.Mutex(true, InstanceName, out created);
            }
            catch (UnauthorizedAccessException)
            {
                // Held by an elevated copy (after "Run as admin"): just ask it to show.
                try { using (var show = System.Threading.EventWaitHandle.OpenExisting(ShowEventName)) show.Set(); } catch (Exception) { }
                return;
            }
            if (!created)
            {
                // An elevated relaunch (--read-fans), or a restart after a crash or hang, waits for the
                // copy it replaces to exit.
                bool acquired = false;
                if (Array.IndexOf(args, AppRecovery.RelaunchArg) >= 0)
                {
                    AppRecovery.WaitForPrevious(args);
                    try { acquired = instance.WaitOne(10000); } catch (System.Threading.AbandonedMutexException) { acquired = true; }
                }
                else if (Array.IndexOf(args, "--read-fans") >= 0)
                    try { acquired = instance.WaitOne(10000); } catch (System.Threading.AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    try { using (var show = System.Threading.EventWaitHandle.OpenExisting(ShowEventName)) show.Set(); }
                    catch (Exception) { }
                    instance.Dispose();
                    return;
                }
            }
        }
        using (instance)
        using (var panel = new ControlPanel(preview))
        {
            if (Array.IndexOf(args, "--touch-bar") >= 0)
                panel.Shown += delegate { panel.ShowTouchBarCustomizer(); };
            if (Array.IndexOf(args, "--fans-power") >= 0)
                panel.Shown += delegate { panel.ShowFansAndPower(); };
            if (Array.IndexOf(args, "--tools") >= 0)
                panel.Shown += delegate { panel.ShowTools(); };
            if (Array.IndexOf(args, "--settings") >= 0)
                panel.Shown += delegate { panel.ShowSettings(); };
            if (Array.IndexOf(args, "--trackpad-settings") >= 0)
                panel.Shown += delegate { panel.ShowTrackpadSettings(panel); };
            if (Array.IndexOf(args, "--trackpad") >= 0)
                panel.Shown += delegate { panel.ShowTrackpadSupport(); };
            if (Array.IndexOf(args, "--audio") >= 0)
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
        coolingSupported = String.Equals(manufacturer, "Apple Inc.", StringComparison.OrdinalIgnoreCase);   // every Intel Mac
        Text = "openbootcamp";   // the model is shown in the header
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.F("Segoe UI", 10);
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
        IntPtr ensureHandle = Handle;   // so show/toggle signals can BeginInvoke from the start
        if (!preview && !HelperMode)
        {
            SetUpTray();
            ListenForShow();
            StartAppGuard();
            AppRecovery.Start(this);
            KeyboardBacklight.Start();
            TrackpadGestures.Start();
            TouchBarIdle.Start();
            RegisterPowerSettingNotification(Handle, ref LidSwitch, 0);
        }
        Shown += async delegate
        {
            try { await InitialLoad(); UpdateHero(); }
            catch (Exception ex) { TouchBarLog.Write("Startup: " + ex); if (!IsDisposed) status.Text = "Some readings failed to load: " + ex.Message; }
        };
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

    private Header touchHeader;
    private FlatButton touchSetup, touchCustomize, fanCurvesButton;
    private int fanRowLeft, fanRowRight, fanCurvesHalf;
    private bool fanRowMeasured, touchRowMeasured;
    private int touchRowLeft, touchRowRight, touchHalfWidth;
    private bool quitting;

    private static Header SmallHeader(string glyph, string title)
    {
        var h = new Header(glyph, title) { DetailSize = 9.5f };
        h.Font = Theme.F("Segoe UI Semibold", 11f);
        return h;
    }

    private static Tile SmallTile(string glyph, string caption)
    {
        var t = new Tile(glyph, caption) { GlyphSize = 17 };
        t.Font = Theme.F("Segoe UI", 9f);
        return t;
    }

    private static FlatButton SmallButton(string glyph, string caption)
    {
        var b = new FlatButton(glyph, caption);
        b.Font = Theme.F("Segoe UI", 9.5f);
        return b;
    }

    // Compact tray panel in the spirit of G-Helper: a header with live readings, then one card per section.
    private Hero hero;

    private static Card NewCard(Control body, int y)
    {
        return Place(body, new Card(), Margin_, y, ContentWidth, 10);
    }

    private static int EndCard(Card card, int innerBottom)
    {
        card.Height = innerBottom + Card.Pad;
        return card.Bottom + 10;
    }

    private int BuildMain(Panel body)
    {
        const int M = Margin_, W = ContentWidth, P = Card.Pad, IW = ContentWidth - 2 * Card.Pad;
        int y = 14;

        hero = Place(body, new Hero(FriendlyModel(model)), M + 2, y, W - 2, 44);
        y += 44 + 12;

        // ── Performance: power mode, CPU watts, Turbo Boost
        Card perf = NewCard(body, y);
        int cy = P - 2;
        powerHeader = Place(perf, SmallHeader("", "Power: —"), P, cy, IW, 26);
        cy += 32;
        string[] modeGlyphs = { "", "", "", "" };
        string[] modeShort = { "Quiet", "Balanced", "Turbo", "Custom" };
        for (int i = 0; i < modeTiles.Length; i++)
        {
            int mode = i;
            int x = P + i * (IW + 6) / 4;
            modeTiles[i] = Place(perf, SmallTile(modeGlyphs[i], modeShort[i]), x, cy, (IW + 6) / 4 - 6, 54);
            modeTiles[i].Click += async delegate { await SelectPowerMode(mode); };
        }
        cy += 54 + 12;
        cpuHeader = Place(perf, new Header("", "CPU power") { DetailSize = 8.5f, Font = Theme.F("Segoe UI", 9.5f) }, P, cy, IW, 22);
        cy += 24;
        cpuSlider = Place(perf, new Slider { Minimum = PowerPresets.MinWatts, Maximum = PowerPresets.MaxSustained, Value = PowerPresets.Limits[1][0], AccessibleName = "Sustained CPU power limit" }, P - 4, cy, IW - 46, 26);
        cpuValue = Place(perf, new Caption("—", 10f), P + IW - 46, cy - 2, 46, 30);
        cpuValue.TextAlign = ContentAlignment.MiddleRight;
        cpuSlider.ValueChanged += delegate { cpuValue.Text = cpuSlider.Value + " W"; };
        cpuSlider.Committed += async delegate { await ApplyCpuSlider(); };
        cy += 32;
        boostCheck = Place(perf, new Check("Turbo Boost") { Font = Theme.F("Segoe UI", 9.5f) }, P, cy, IW, 26);
        boostCheck.CheckedChanged += delegate { BoostToggled(); };
        cy += 26;
        y = EndCard(perf, cy);

        // ── Fans
        int fansTop = y;
        Card fans = NewCard(body, y);
        cy = P - 2;
        fanHeader = Place(fans, SmallHeader("", "Fans: Auto"), P, cy, IW, 26);
        cy += 32;
        string[] fanGlyphs = { "", "", "" };
        for (int i = 0; i < fanTiles.Length; i++)
        {
            int mode = i;
            int x = P + i * (IW + 6) / 3;
            fanTiles[i] = Place(fans, SmallTile(fanGlyphs[i], FanModeNames[i]), x, cy, (IW + 6) / 3 - 6, 50);
            fanTiles[i].Click += async delegate { await SelectFanMode(mode); };
        }
        fanTiles[0].Selected = true;
        cy += 50 + 8;
        // Fan messages (setup progress, errors) show in the window's status line instead of a row of
        // their own; routine "reading fans" notes are not shown at all.
        fanStatus = new Caption("", 8.5f, Theme.Muted) { Visible = false };
        fans.Controls.Add(fanStatus);
        fanStatus.TextChanged += delegate
        {
            string t = fanStatus.Text;
            if (status != null && !String.IsNullOrEmpty(t) && !t.StartsWith("Last reading") && t != "Reading fans.") status.Text = t;
        };
        coolingButton = Place(fans, SmallButton("", "Set up"), P, cy, (IW - 6) / 2, 30);
        coolingButton.Click += async delegate { await CoolingButtonClicked(); };
        var curves = fanCurvesButton = Place(fans, SmallButton("", "Fan curves"), P + (IW + 6) / 2, cy, (IW - 6) / 2, 30);
        curves.Click += delegate { ShowFansAndPower(); };
        cy += 30;
        y = EndCard(fans, cy);
        if (MacModels.Current.Fans == 0 && !preview) { fans.Visible = false; y = fansTop; }   // 12-inch MacBook: fanless

        // ── Touch Bar
        Card touch = NewCard(body, y);
        cy = P - 2;
        touchHeader = Place(touch, SmallHeader("", "Touch Bar"), P, cy, IW, 26);
        cy += 30;
        touchValue = Place(touch, new Caption("Backlight: —", 9f, Theme.Muted), P, cy, 112, 26);
        touchSlider = Place(touch, new Slider { Minimum = 0, Maximum = 2, Step = 1, Value = 2, AccessibleName = "Touch Bar brightness" }, P + 108, cy, IW - 108, 26);
        touchSlider.ValueChanged += delegate { touchValue.Text = "Backlight: " + TouchBarLevels[touchSlider.Value]; };
        // Applied live while dragging (only when the level changes), not just on release.
        touchSlider.ValueChanged += async delegate { await ApplyTouchBarBrightness(); };
        cy += 32;
        // Keyboard backlight (Apple's keyboard driver) and whether the room's light adjusts it.
        keyboardValue = Place(touch, new Caption("Keyboard: —", 9f, Theme.Muted), P, cy, 112, 26);
        keyboardSlider = Place(touch, new Slider { Minimum = 0, Maximum = 20, Step = 1, Value = 10, AccessibleName = "Keyboard brightness" }, P + 108, cy, IW - 108, 26);
        keyboardSlider.ValueChanged += delegate
        {
            keyboardValue.Text = "Keyboard: " + (keyboardSlider.Value * 5) + " %";
            if (loadingKeyboard || preview) return;
            float level = keyboardSlider.Value / 20f;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { KeyboardBacklight.Set(level); });
        };
        cy += 32;
        // Set once in Settings (Keyboard): not placed on the card. The loading code and the handler
        // below still use it, so Settings toggles this one.
        keyboardAuto = new Check("Adjust keyboard brightness to the room's light");
        keyboardAuto.CheckedChanged += delegate
        {
            if (loadingKeyboard || preview) return;
            bool on = keyboardAuto.Checked;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { KeyboardBacklight.Automatic = on; } catch (Exception ex) { TouchBarLog.Write("Keyboard brightness: " + ex.Message); } });
            status.Text = on ? "Keyboard brightness follows the room's light." : "Keyboard brightness stays where you set it.";
        };
        var customize = touchCustomize = Place(touch, SmallButton("", "Customize"), P, cy, (IW - 6) / 2, 32);
        customize.Click += delegate { ShowTouchBarCustomizer(); };
        touchSetup = Place(touch, SmallButton("", "Set up"), P + (IW + 6) / 2, cy, (IW - 6) / 2, 32);
        touchSetup.Enabled = !preview;
        touchSetup.Click += async delegate { await TouchBarSetupClicked(); };
        MacModel mac = MacModels.Current;
        bool knownModel = mac.Fans >= 0;
        if (knownModel && !mac.TouchBar)
        {
            customize.Unavailable = touchSetup.Unavailable = "This Mac has no Touch Bar.";
            touchSlider.Enabled = false;
        }
        else if (knownModel && !mac.T2)
            customize.Unavailable = touchSetup.Unavailable = "Custom Touch Bar layouts need a 2018 or later MacBook Pro (T2 chip). This Mac's Touch Bar uses the older T1 chip.";
        cy += 32;
        y = EndCard(touch, cy);

        // ── Battery
        Card battery = NewCard(body, y);
        cy = P - 2;
        batteryHeader = Place(battery, SmallHeader("", "Battery"), P, cy, IW, 26);
        cy += 30;
        batteryDetail = Place(battery, new Caption("Reading battery health…", 8.5f, Theme.Muted), P, cy, IW - 128, 32);
        var limit = Place(battery, SmallButton("", "Charge limit"), P + IW - 122, cy, 122, 30);
        limit.Enabled = !preview;
        if (!coolingSupported || !MacModels.Current.Laptop) limit.Unavailable = "The charge limit is for Mac laptops (it holds the battery below full).";
        else if (!ChargeLimit.DriverInstalled())
            limit.Unavailable = "Needs the Apple SMC driver from Macs Fan Control 1.5.16. Re-run the openbootcamp installer and tick \"Macs Fan Control\" to add it.";
        limit.Click += async delegate
        {
            limit.Enabled = false;
            try { await ShowChargeLimit(); }
            finally { if (!limit.IsDisposed) limit.Enabled = true; }
        };
        cy += 32;
        y = EndCard(battery, cy);

        // Keep awake (left): click toggles; right-click, Shift+F10 or the menu key picks a duration.
        var awake = Place(body, SmallButton("\uE706", "Keep awake"), M, y, (W - 6) / 2, 34);
        awake.AccessibleDescription = "Stops the Mac from sleeping. Right-click for a time limit.";
        Action showAwake = delegate
        {
            awake.Primary = KeepAwake.Active;
            awake.Text = !KeepAwake.Active ? "Keep awake"
                : KeepAwake.Until.HasValue ? "Awake until " + KeepAwake.Until.Value.ToString("t") : "Keeping awake";
            awake.Invalidate();
        };
        // Control raises Click for every mouse button, so a right-click must not also toggle.
        bool rightPressed = false;
        awake.MouseDown += delegate(object sender, MouseEventArgs e) { rightPressed = e.Button != MouseButtons.Left; };
        awake.MouseUp += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) KeepAwakeMenu(awake);
        };
        awake.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) { KeepAwakeMenu(awake); e.Handled = true; }
        };
        awake.Click += delegate
        {
            if (rightPressed) { rightPressed = false; return; }
            if (KeepAwake.Active) KeepAwake.Stop(); else KeepAwake.Start(null, KeepAwake.DefaultScreenOn);
        };
        Action onAwakeChanged = delegate { if (!awake.IsDisposed) showAwake(); };
        KeepAwake.Changed += onAwakeChanged;
        awake.Disposed += delegate { KeepAwake.Changed -= onAwakeChanged; };
        showAwake();
        // Restart in macOS (right): one-time boot into macOS, the way Boot Camp and macOS `bless` do it.
        // Startup Disk: like macOS's Startup Disk, a list of the systems this Mac can start.
        var macos = Place(body, SmallButton("\uE7E8", "Startup Disk\u2026"), M + (W + 6) / 2, y, (W - 6) / 2, 34);
        macos.Enabled = !preview;
        macos.Click += async delegate
        {
            var choices = await System.Threading.Tasks.Task.Run(() => MacBoot.Choices());
            if (IsDisposed) return;
            ShowStartupMenu(macos, choices, !MacBoot.FirmwareReadable);
        };

        y += 34 + 10;

        // Check for updates lives in About (and the startup check still notifies on its own).

        status = Place(body, new Caption("", 8.5f, Theme.Muted), M + 4, y - 2, W - 8, 30);
        status.TextAlign = ContentAlignment.TopLeft;
        y += 30;

        // Footer: settings menu, tools, about, quit
        string[] glyphs = { "", "", "", "" };
        string[] names = { "Settings", "Tools", "About", "Quit" };
        var footer = new FlatButton[4];
        for (int i = 0; i < 4; i++)
            footer[i] = Place(body, SmallButton(glyphs[i], names[i]), M + i * (W + 6) / 4, y, (W + 6) / 4 - 6, 32);
        footer[0].Click += delegate { ShowSettings(); };
        footer[1].Click += delegate { ShowTools(); };
        footer[2].Click += delegate { ShowAbout(); };
        footer[3].Click += delegate { Quit(); };
        y += 32 + 14;

        refreshTimer = new Timer { Interval = 3000 };
        // Don't wake every 3 s for the app's whole life in the tray.
        VisibleChanged += delegate { if (refreshStarted) refreshTimer.Enabled = Visible; };
        refreshTimer.Tick += async delegate
        {
            if (!Visible || ticking) return;   // hidden in the tray, or the last refresh is still running
            ticking = true;
            try
            {
                if (!preview) await RefreshTdp();
                UpdateHero();
                if (autoRefreshCooling && Visible && coolingReady && !readingFans && fanControlStop == null)
                    await RefreshCooling(false);
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Refresh failed: " + ex.Message); }
            finally { ticking = false; }
        };
        return y;
    }

    private static void KeepAwakeMenu(Control anchor)
    {
        var menu = new ContextMenuStrip();
        var items = KeepAwake.MenuItem().DropDownItems;
        while (items.Count > 0) menu.Items.Add(items[0]);   // moving an item removes it from the source
        menu.Closed += delegate { menu.BeginInvoke((Action)menu.Dispose); };   // one menu per right-click: free it
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private void Quit()
    {
        quitting = true;
        Close();
    }

    // ───────────────────────────── Touch Bar driver status ─────────────────────────────

    private string touchBarPath;

    private async Task UpdateTouchBarStatus()
    {
        if (preview) { touchHeader.SetDetail("Preview"); return; }
        if (MacModels.Current.Fans >= 0 && !MacModels.Current.TouchBar) { touchHeader.SetDetail("Not on this Mac"); return; }
        string path = null;
        bool displayWorks = true;
        try { path = await Task.Run(() => TouchBarDisplay.Find()); }
        catch (Exception ex) { Trace.WriteLine("Touch Bar discovery: " + ex.Message); }
        // No driver of ours: is Apple's actually drawing on the bar, or is it black?
        if (path == null)
            try { displayWorks = await Task.Run(() => TouchBarInboxSetup.DisplayWorking()); } catch (Exception) { }
        touchBarPath = path;
        if (touchHeader.IsDisposed) return;
        if (path == null)
        {
            touchHeader.SetDetail(displayWorks ? "Apple driver · not customizable" : "No display driver · set up to fix");
            touchSetup.Text = "Set up";
        }
        else
        {
            touchHeader.SetDetail(TouchBarSerial.IsSerial(path) ? "Windows drivers · active"
                : TouchBarDisplay.IsKernelDriver(path) ? "DFRDisplayKm · active" : "WinUSB · active");
            touchSetup.Text = "Restore Apple";
        }
        // Set up is the next step, so it sits on the card; restoring Apple's driver is rare and
        // undoes the customizing, so it lives in Tools and Customize gets the whole row.
        bool setUp = path != null;
        if (!touchRowMeasured) { touchRowLeft = touchCustomize.Left; touchRowRight = touchSetup.Right; touchHalfWidth = touchCustomize.Width; touchRowMeasured = true; }
        touchSetup.Visible = !setUp;
        touchCustomize.Width = setUp ? touchRowRight - touchRowLeft : touchHalfWidth;
        touchSetup.Invalidate();
    }

    private async Task TouchBarSetupClicked()
    {
        bool install = touchBarPath == null;
        string question = install
            ? "Switch the Touch Bar to drivers built into Windows so openbootcamp can show custom layouts?\n\n"
              + "No Test Mode or extra driver is needed. Windows will ask for administrator permission."
            : "Return the Touch Bar to Apple's driver?\n\nCustom layouts, the lock-screen Touch Bar and Fn tracking will be removed. "
              + "Windows will ask for administrator permission.";
        if (MessageBox.Show(this, question, "Touch Bar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        touchSetup.Enabled = false;
        status.Text = install ? "Setting up the Touch Bar…" : "Restoring Apple's Touch Bar driver…";
        if (!install) StopTouchBar();   // free the port before the device is removed
        string error;
        try { error = await Task.Run(() => TouchBarDriverSetup.Launch(install)); }
        catch (Exception ex) { error = ex.Message; }
        if (IsDisposed) return;
        touchSetup.Enabled = true;
        if (error != null)
        {
            status.Text = error;
            await UpdateTouchBarStatus();
            if (!install && touchBarPath != null) await StartTouchBar();   // Restore failed: give the bar back
            return;
        }
        for (int i = 0; i < 20; i++)
        {
            await UpdateTouchBarStatus();
            if ((touchBarPath != null) == install) break;
            await Task.Delay(500);
        }
        if (install)
        {
            SetStartOnLogin(true);
            await StartTouchBar();
            status.Text = touchBarPath != null ? "Touch Bar ready. Customize it to change the layout." : "Setup finished, but the Touch Bar display did not appear.";
        }
        else
            status.Text = "Apple's Touch Bar driver is back.";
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
        // Background read for Settings; left unknown (null) if the service can't answer.
        var wifiRead = System.Threading.Tasks.Task.Run(() =>
        {
            try { wifiRecoveryState = PowerClient.WifiRecovery(null); }
            catch (Exception) { wifiRecoveryState = null; }
        });
        UpdateCoolingUi();
        await RefreshTdp();
        refreshStarted = true;
        refreshTimer.Enabled = Visible;
        var battery = UpdateBattery();
        var touch = ReadTouchBarBrightness();
        var touchStart = StartTouchBar();
        var touchStatus = UpdateTouchBarStatus();
        if (coolingSupported && !coolingReady && !readingFans
            && (MfcSmc.Available() || (CoolingHardware.FindModule() != null && !CoolingHardware.DriverMissing())))
            await RefreshCooling(false);
        await battery;
        await touch;
        await touchStart;
        await touchStatus;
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
                // The plan changed outside openbootcamp; read it again and retry once.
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

    // ───────────────────────────── Fans ─────────────────────────────

    private string CoolingActionText()
    {
        return coolingNeedsAdmin ? "Run as admin" : coolingReady ? "Refresh" : "Set up cooling";
    }

    private void UpdateCoolingUi()
    {
        fanHeader.Text = "Fans: " + FanModeNames[fanMode];
        for (int i = 0; i < fanTiles.Length; i++)
            fanTiles[i].Selected = i == fanMode;
        coolingButton.Text = CoolingActionText();
        coolingButton.Enabled = coolingSupported && !preview && !readingFans;
        // Once cooling works (readings refresh on their own), the button is only clutter; it stays
        // when readings are set to manual in Settings.
        bool showCooling = !coolingReady || coolingNeedsAdmin || !autoRefreshCooling;
        if (coolingButton.Visible != showCooling)
        {
            // From the buttons' own (already DPI-scaled) bounds: the row runs from the cooling
            // button's left edge to the curves button's right edge.
            if (!fanRowMeasured) { fanRowLeft = coolingButton.Left; fanRowRight = fanCurvesButton.Right; fanCurvesHalf = fanCurvesButton.Left; fanRowMeasured = true; }
            coolingButton.Visible = showCooling;
            int left = showCooling ? fanCurvesHalf : fanRowLeft;
            fanCurvesButton.SetBounds(left, fanCurvesButton.Top, fanRowRight - left, fanCurvesButton.Height);
        }
        if (lastCoolingReading != null)
        {
            double[] s = lastCoolingReading.Speeds;
            fanHeader.SetDetail(String.Join("  ·  ", Array.ConvertAll(s, v => v.ToString("N0"))) + " RPM");
            // The fan speed is on the Fans card: the Power card shows only the CPU temperature.
            powerHeader.SetDetail(lastCoolingReading.Temperature.HasValue
                ? "CPU: " + Units.Format(lastCoolingReading.Temperature.Value) : "");
        }
        else
        {
            fanHeader.SetDetail("— RPM");
            powerHeader.SetDetail("CPU: — " + Units.Suffix);
        }
        if (String.IsNullOrEmpty(fanStatus.Text))
            fanStatus.Text = !coolingSupported ? "Fan control needs an Intel Mac."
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
                        Quit();   // the elevated copy replaces this one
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
            if (!IsDisposed) fanStatus.Text = "Last reading at " + DateTime.Now.ToString("T") + ".";
        }
        catch (CoolingHardware.SmcBusyException ex)
        {
            // Usually momentary: keep the last reading and the ready state. With no reading yet, say why.
            if (lastCoolingReading == null && !IsDisposed)
                fanStatus.Text = System.Diagnostics.Process.GetProcessesByName("MacsFanControl").Length > 0
                    ? "Macs Fan Control is using the fans. Quit it to control them here." : ex.Message;
        }
        catch (Win32Exception ex)
        {
            coolingReady = false;
            lastCoolingReading = null;
            coolingNeedsAdmin = ex.NativeErrorCode == 5;
            if (!IsDisposed) fanStatus.Text = ex.NativeErrorCode == 1223 ? "PawnIO setup canceled. Retry when ready."
                : coolingNeedsAdmin ? "Reading the fans needs administrator access." : ex.Message;
        }
        catch (Exception ex)
        {
            coolingReady = false;
            lastCoolingReading = null;
            if (!IsDisposed) fanStatus.Text = ex.Message;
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
        resumeFanMode = -1;   // a choice made after wake replaces the one from before sleep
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
        // A routine fan reading may be in progress: wait for it rather than ignoring the tap.
        for (int i = 0; i < 50 && readingFans && fanControlStop == null; i++) await Task.Delay(100);
        if (!coolingReady || readingFans)
        {
            fanStatus.Text = !coolingSupported ? "Fan control needs an Intel Mac."
                : System.Diagnostics.Process.GetProcessesByName("MacsFanControl").Length > 0 ? "Macs Fan Control is using the fans. Quit it to control them here."
                : MfcSmc.Available() ? "The fans are still being read. Try again in a moment." : "Set up cooling before switching fan modes.";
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
                    if (fanStatus.IsDisposed || stop.IsCancellationRequested || fanControlStop != stop) return;
                    if (message.StartsWith(CoolingHardware.ReadingTag, StringComparison.Ordinal))
                    {
                        try { lastCoolingReading = CoolingHardware.ParseReading(message); UpdateCoolingUi(); UpdateHero(); }
                        catch (FormatException) { }
                        return;
                    }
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
            PowerLimitsService.WriteFileSafely(FanCurvesPath, text.ToString());
        }
        catch (Exception) { }
    }

    // ───────────────────────────── Touch Bar brightness ─────────────────────────────

    private Caption keyboardValue;
    private Slider keyboardSlider;
    private Check keyboardAuto;
    private bool loadingKeyboard;

    // Shows the keyboard level and the automatic setting; greys them out without Apple's keyboard driver.
    private async Task ReadKeyboardBrightness()
    {
        if (keyboardSlider == null || keyboardSlider.IsDisposed) return;
        bool available = !preview && await Task.Run(() => { try { return KeyboardBacklight.Available; } catch (Exception) { return false; } });
        if (keyboardSlider.IsDisposed) return;
        loadingKeyboard = true;
        keyboardSlider.Value = (int)Math.Round(KeyboardBacklight.Level * 20);
        keyboardAuto.Checked = KeyboardBacklight.Automatic;
        keyboardValue.Text = available || preview ? "Keyboard: " + (keyboardSlider.Value * 5) + " %" : "Keyboard: —";
        keyboardSlider.Enabled = keyboardAuto.Enabled = available || preview;
        loadingKeyboard = false;
    }

    private async Task ReadTouchBarBrightness()
    {
        await ReadKeyboardBrightness();
        try
        {
            TouchBarBacklightMode mode = await Task.Run(delegate
            {
                using (var backlight = TouchBarBacklight.Open())
                    return backlight.ReadMode();
            });
            if (touchSlider.IsDisposed) return;
            touchSlider.Value = mode == TouchBarBacklightMode.Off ? 0 : mode == TouchBarBacklightMode.Full ? 2 : 1;
            appliedBacklight = touchSlider.Value;
            touchValue.Text = "Backlight: " + TouchBarLevels[touchSlider.Value];
        }
        catch (Exception)
        {
            if (IsDisposed) return;
            touchValue.Text = "Brightness: unavailable";
            touchSlider.Enabled = false;
        }
    }

    private int appliedBacklight = -1, wantedBacklight = -1;
    private bool applyingBacklight;

    // Sends the slider level to the Touch Bar. While a write is in flight, newer values are
    // coalesced so dragging never queues up stale writes.
    private async Task ApplyTouchBarBrightness()
    {
        if (preview) return;
        wantedBacklight = touchSlider.Value;
        if (applyingBacklight) return;
        applyingBacklight = true;
        try
        {
            while (wantedBacklight != appliedBacklight)
            {
                int level = wantedBacklight;
                var mode = new[] { TouchBarBacklightMode.Off, TouchBarBacklightMode.Dim, TouchBarBacklightMode.Full }[level];
                await Task.Run(delegate
                {
                    using (var backlight = TouchBarBacklight.Open())
                        backlight.SetMode(mode);
                });
                if (IsDisposed) return;
                appliedBacklight = level;
                TouchBarIdle.UserChanged();
                status.Text = "Touch Bar brightness set to " + TouchBarLevels[level].ToLowerInvariant() + ".";
            }
        }
        catch (Exception ex) { status.Text = ex.Message; appliedBacklight = -1; }
        finally { applyingBacklight = false; }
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
                key.DeleteValue("T2 Control", false);   // entry written by versions before the rename
            }
            status.Text = enabled ? "openbootcamp will start in the tray when you sign in." : "openbootcamp will no longer start on login.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    // Downloads and checks the installer, then runs it and closes openbootcamp so it can be replaced.
    private bool checkingUpdates;

    // From About: checks, and installs only after the user agrees. Progress shows in the status line.
    private async System.Threading.Tasks.Task CheckForUpdates()
    {
        if (checkingUpdates || preview) return;
        checkingUpdates = true;
        try
        {
            status.Text = "Checking for updates\u2026";
            UpdateCheck.Result r = await System.Threading.Tasks.Task.Run(() => UpdateCheck.Run());
            if (IsDisposed) return;
            status.Text = "";
            string current = UpdateCheck.Current.ToString(3);
            if (r.Error != null)
                MessageBox.Show(this, r.Error, "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (!r.Newer)
                MessageBox.Show(this, "You have the latest version (" + current + ").", "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (r.SetupUrl == null)
            {
                // No installer with a checksum to verify: offer the release page instead.
                if (MessageBox.Show(this, "openbootcamp " + r.Latest.ToString(3) + " is available. You have " + current + ".\n\nOpen the download page?",
                    "Check for updates", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenAsUser(r.Page);
            }
            else if (MessageBox.Show(this, "openbootcamp " + r.Latest.ToString(3) + " is available. You have " + current + ".\n\n"
                + "Download and install it now? openbootcamp will close while the installer runs.",
                "Check for updates", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                await InstallUpdate(r);
        }
        finally { checkingUpdates = false; }
    }

    private async System.Threading.Tasks.Task InstallUpdate(UpdateCheck.Result r)
    {
        string file;
        status.Text = "Downloading update\u2026";
        try
        {
            file = await System.Threading.Tasks.Task.Run(() => UpdateCheck.Download(r, pct =>
            {
                if (pct < 0 || status.IsDisposed) return;
                try { status.BeginInvoke((Action)delegate { status.Text = "Downloading update\u2026 " + pct + "%"; }); }
                catch (InvalidOperationException) { }
            }));
        }
        catch (Exception ex)
        {
            if (!status.IsDisposed) status.Text = "";
            if (MessageBox.Show(this, "The update couldn't be downloaded: " + ex.Message + "\n\nOpen the download page instead?",
                "Check for updates", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                OpenAsUser(r.Page);
            return;
        }
        if (!status.IsDisposed) status.Text = "Starting the installer…";
        try { using (Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) })) { } }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The installer couldn't start: " + ex.Message, "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Quit();
    }

    // Through Explorer, so the browser opens as the signed-in user rather than elevated.
    private void OpenAsUser(string url)
    {
        try { using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\"") { UseShellExecute = false })) { } }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't open the browser: " + ex.Message + "\n\n" + url, "Check for updates"); }
    }

    private async void ShowAbout()
    {
        if (MessageBox.Show(this,
            "openbootcamp " + UpdateCheck.Current.ToString(3) + "\n\nPower modes, fan control, Touch Bar and battery tools for Intel Macs with the Apple T2 chip running Windows.\n\n"
            + "Model: " + (String.IsNullOrEmpty(model) ? "Unknown" : model) + "\nManufacturer: " + manufacturer
            + "\n\nIncludes HidSharp, NAudio, PawnIO modules and code adapted from DFRContentHost and BootCampPerformanceControl. See the bundled licenses."
            + (preview ? "" : "\n\nCheck for updates now?"),
            "About openbootcamp", preview ? MessageBoxButtons.OK : MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
        {
            try { await CheckForUpdates(); }
            catch (Exception ex) { if (!IsDisposed) status.Text = "Update check failed: " + ex.Message; }
        }
    }

    private void SetUpTray()
    {
        var menu = new ContextMenuStrip();
        // Rebuilt on every open so Keep awake shows its current state and time left.
        menu.Opening += delegate
        {
            while (menu.Items.Count > 0) menu.Items[0].Dispose();   // disposing removes it; Clear() would leak them
            menu.Items.Add("Open openbootcamp", null, delegate { OpenFromTray(); });
            menu.Items.Add(KeepAwake.MenuItem());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { Quit(); });
        };
        menu.Items.Add("Open openbootcamp");   // placeholder so the menu opens; replaced in Opening
        KeepAwake.Changed += delegate
        {
            if (trayIcon == null) return;
            string text = KeepAwake.Active ? "openbootcamp: keeping " + (KeepAwake.Until.HasValue ? "awake until " + KeepAwake.Until.Value.ToString("t") : "awake") : "openbootcamp";
            trayIcon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        };
        trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application, Text = "openbootcamp", ContextMenuStrip = menu, Visible = true
        };
        trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                OpenFromTray();
        };
        trayIcon.BalloonTipClicked += delegate { OpenFromTray(); };
    }

    private void OpenFromTray()
    {
        Show();
        var keyboard = ReadKeyboardBrightness();   // the Touch Bar may have changed it meanwhile
        WindowState = FormWindowState.Normal;
        // Open just above the notification area, like a tray flyout.
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        // Keep the whole window, title bar included, on that screen (a shorter second monitor, a top taskbar).
        if (Height > area.Height) Height = area.Height;
        Location = new Point(Math.Max(area.Left, area.Right - Width - Theme.Si(12)),
            Math.Max(area.Top, area.Bottom - Height - Theme.Si(12)));
        TopMost = true;
        TopMost = false;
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
        // The close button hides to the tray; Quit (footer or tray menu) exits.
        if (!quitting && trayIcon != null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (fanControlStop != null)
        {
            fanControlStop.Cancel();
            // At shutdown or sign-out a cancelled close would veto it, and the worker may be ended
            // before it restores: hand the fans back to the SMC here, waiting at most 2 seconds.
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                // The cancelled worker restores the fans itself and then releases the SMC lock: wait
                // for that, then check (and fix) them here in case it was ended first.
                try { Task.Run(() => CoolingHardware.RestoreAutomaticFans(3500)).Wait(4500); } catch (Exception) { }
                return;
            }
            closeAfterFanStop = true;
            quitting = true;   // the Close() after the fans are restored must exit, not hide to the tray
            fanStatus.Text = "Restoring automatic fan control before quitting…";
            e.Cancel = true;
        }
    }

    private int resumeFanMode = -1;
    private bool ticking;
    private volatile object wifiRecoveryStateBox;
    private bool? wifiRecoveryState { get { return (bool?)wifiRecoveryStateBox; } set { wifiRecoveryStateBox = value; } }

    // After wake: restart a fan curve or boost that sleep interrupted, and refresh the power readings
    // (the service re-applies the watt limits itself).
    private async Task AfterResume()
    {
        try
        {
            await Task.Delay(5000);   // let the SMC and drivers settle
            if (IsDisposed) return;
            // The pre-sleep run may still be winding down after a slow wake: give it time to finish.
            for (int i = 0; i < 20 && (fanControlStop != null || readingFans) && !IsDisposed; i++)
                await Task.Delay(500);
            if (IsDisposed) return;
            int mode = resumeFanMode;   // read late: a mode chosen during the wait clears it
            resumeFanMode = -1;
            if ((mode == 1 || mode == 2) && fanControlStop == null && !readingFans && coolingReady)
                await SelectFanMode(mode);
            if (!IsDisposed) await RefreshTdp();
        }
        catch (Exception ex) { TouchBarLog.Write("After resume: " + ex.Message); }
    }

    private static Guid LidSwitch = new Guid("ba3e0f4d-b817-4094-a2d1-d4d1e1fde12a");   // GUID_LIDSWITCH_STATE_CHANGE
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);

    protected override void WndProc(ref Message message)
    {
        // Sign-out, shutdown or an installer (Restart Manager) closing apps: exit for real, so the
        // tray icon is removed instead of being left behind as a ghost when the process is ended.
        // WM_ENDSESSION with TRUE: the session really ends (a vetoed shutdown must not change the X button).
        if (message.Msg == 0x0016 /* WM_ENDSESSION */ && message.WParam != IntPtr.Zero)
            quitting = true;
        const int PowerBroadcast = 0x0218;
        // Lid closed: keyboard backlight off (it would otherwise glow under the closed lid with an
        // external display or sleep disabled); back on when it opens.
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == 0x8013 && message.LParam != IntPtr.Zero)
        {
            var setting = (Guid)System.Runtime.InteropServices.Marshal.PtrToStructure(message.LParam, typeof(Guid));
            if (setting == LidSwitch && System.Runtime.InteropServices.Marshal.ReadInt32(message.LParam, 16) >= 4)
                KeyboardBacklight.LidClosed = System.Runtime.InteropServices.Marshal.ReadInt32(message.LParam, 20) == 0;
        }
        const int Suspend = 0x0004;
        const int PowerStatusChange = 0x000A;
        const int ResumeAutomatic = 0x0012;
        if (message.Msg == PowerBroadcast && (message.WParam.ToInt64() == ResumeAutomatic || message.WParam.ToInt64() == 0x0007))
            KeyboardBacklight.Resumed();
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == ResumeAutomatic)
        {
            ResumeTouchBar();
            KeyboardBacklight.Start();
            BeginInvoke((Action)(async () =>
            {
                try { await AfterResume(); }
                catch (Exception ex) { TouchBarLog.Write("After resume: " + ex.Message); }
            }));
        }
        if (message.Msg == PowerBroadcast && message.WParam.ToInt64() == Suspend && fanControlStop != null)
        {
            resumeFanMode = fanMode;   // the SMC drops manual fan control in sleep: resume it after wake
            fanControlStop.Cancel();
        }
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
        if (disposing) StopAppGuard();
        if (disposing && showWait != null) { showWait.Unregister(null); showEvent.Dispose(); showWait = null; }
        if (disposing && toggleWait != null) { toggleWait.Unregister(null); toggleEvent.Dispose(); toggleWait = null; }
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
        using (Form dialog = Theme.NewWindow("openbootcamp — Tools", 560, 564))
        {
            const int M = 20, W = 520;
            Place(dialog, new Header("\uE90F", "Tools"), M, 16, W, 30);
            const int Third = (W - 16) / 3;
            var drivers = Place(dialog, new FlatButton("\uE772", "Drivers"), M, 56, Third, 44);
            var trackpad = Place(dialog, new FlatButton("\uEFA5", "Trackpad driver"), M + Third + 8, 56, Third, 44);
            var audio = Place(dialog, new FlatButton("\uE767", "Audio"), M + 2 * (Third + 8), 56, Third, 44);
            drivers.Click += delegate { ShowDrivers(); };
            trackpad.Enabled = audio.Enabled = !preview;
            // The trackpad tool only handles the USB trackpad of the 13-inch 2018–2019 MacBook Pro (A1989).
            string id = MacModels.Current != null ? MacModels.Current.Id : null;
            if (id != null && !String.Equals(id, "MacBookPro15,2", StringComparison.OrdinalIgnoreCase))
                trackpad.Unavailable = "The trackpad tool is for the 13-inch 2018–2019 MacBook Pro (A1989): it backs up Apple's trackpad driver and "
                    + "prepares Microsoft's Precision Touchpad driver for it. This Mac's trackpad keeps using Apple's Boot Camp driver, so there is nothing to change here.";
            trackpad.Click += delegate { ShowTrackpadSupport(); };
            audio.Click += delegate { ShowAudioTools(); };
            // Moved here from the main window: rare, and it undoes the Touch Bar customizing.
            var restoreTouch = Place(dialog, new FlatButton("", "Restore Apple Touch Bar"), M, 108, (W - 8) / 2, 40);
            var report = Place(dialog, new FlatButton("", "Diagnostic report…"), M + (W - 8) / 2 + 8, 108, (W - 8) / 2, 40);
            restoreTouch.Enabled = !preview && touchBarPath != null;
            if (touchBarPath == null) restoreTouch.Unavailable = "The Touch Bar already uses Apple's driver (or this Mac has none).";
            restoreTouch.Click += async delegate { dialog.Close(); await TouchBarSetupClicked(); };
            report.Click += delegate { ShowDiagnostics(); };

            var head = Place(dialog, new Header("\uE9D9", "System check"), M, 164, W, 30);
            head.Detail = "Version " + Application.ProductVersion.Replace(".0.0", ".0");
            var list = Place(dialog, new CheckList { Placeholder = preview ? "Disabled in preview mode." : "Checking…" }, M, 206, W, 7 * 40);
            var copy = Place(dialog, new FlatButton("\uE8C8", "Copy report for support"), M, 206 + 7 * 40 + 14, 260, 40);
            var note = Place(dialog, new Caption("", 9f, Theme.Muted), M + 272, 206 + 7 * 40 + 14, W - 272, 40);
            copy.Enabled = false;
            System.Collections.Generic.List<string[]> rows = null;
            copy.Click += async delegate
            {
                copy.Enabled = false;
                note.Text = "Collecting the device list…";
                string text;
                try { text = await Task.Run(() => ChecksText(rows) + Environment.NewLine + BuildReport()); }
                catch (Exception ex) { text = "Report unavailable. " + ex.Message; }
                if (dialog.IsDisposed) return;
                copy.Enabled = true;
                try { Clipboard.SetText(text); note.Text = "Copied. Paste it into your issue or message."; }
                catch (System.Runtime.InteropServices.ExternalException) { note.Text = "The clipboard is busy. Try again."; }
            };
            if (!preview)
                dialog.Shown += async delegate
                {
                    // UI-owned state is read here, on the UI thread.
                    string touch = touchBarPath == null ? null
                        : touchBarHost != null ? touchBarHost.Status + (touchBarHost.FnSupported ? " Fn key tracked." : "") : "Windows driver installed";
                    try { rows = await Task.Run(() => BuildChecks(touch)); }
                    catch (Exception ex) { rows = new System.Collections.Generic.List<string[]> { new[] { "0", "System check", ex.Message } }; }
                    if (dialog.IsDisposed) return;
                    list.Rows = rows;
                    list.Height = Math.Max(1, rows.Count) * Theme.Si(40);
                    list.Invalidate();
                    copy.Top = note.Top = list.Bottom + Theme.Si(14);
                    dialog.ClientSize = new Size(dialog.ClientSize.Width, copy.Bottom + Theme.Si(20));
                    copy.Enabled = true;
                };
            Theme.ShowScaled(dialog, this);
        }
    }
    private string BuildReport()
    {
        const string windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var result = new StringBuilder();
        result.AppendLine("openbootcamp hardware report");
        result.AppendLine("Manufacturer: " + manufacturer);
        result.AppendLine("Model: " + model);
        result.AppendLine("Windows: " + ReadRegistry(windows, "EditionID") + " " + ReadRegistry(windows, "DisplayVersion"));
        result.AppendLine("Build: " + ReadRegistry(windows, "CurrentBuild") + "." + ReadRegistry(windows, "UBR"));
        result.AppendLine();
        result.Append(DebugSection());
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

    // What a bug report needs beyond the device list: how openbootcamp sees this Mac, its service and
    // the Touch Bar, and the end of both Touch Bar logs (the app's, and the service's under Windows\Temp).
    private string DebugSection()
    {
        var s = new StringBuilder();
        Action<string, Func<string>> line = (name, read) =>
        {
            string v;
            try { v = read(); } catch (Exception ex) { v = "error: " + ex.Message; }
            s.AppendLine(name.PadRight(22) + v);
        };
        s.AppendLine("== openbootcamp " + Application.ProductVersion + " ==");
        line("Mac model id", () => MacModels.Current == null ? "(not recognized) " + model : MacModels.Current.Id + " · " + MacModels.Current.Name);
        line("Physical esc", () => MacModels.PhysicalEscape ? "yes" : "no");
        line("Touch Bar frame", () => TouchBarDisplay.Width + " x " + TouchBarDisplay.Height);
        line("Touch Bar device", () => touchBarPath ?? "not found");
        line("Touch Bar host", () => touchBarHost == null ? "not running in this app" : touchBarHost.Status);
        line("Touch Bar service", () =>
        {
            using (var sc = new System.ServiceProcess.ServiceController(TouchBarService.Name))
                return sc.Status + ", " + sc.StartType;
        });
        line("Power service", () =>
        {
            PowerState p = PowerClient.Get();
            return p.Available ? "PL1 " + p.Pl1 + " W, PL2 " + p.Pl2 + " W, rated " + p.RatedTdp + " W" : "unavailable: " + p.Error;
        });
        line("Firmware limit", () =>
        {
            double[] f = PowerClient.Firmware();
            return f == null || f.Length < 3 ? "unknown" : "PL1 " + f[0] + " W, PL2 " + f[1] + " W, PROCHOT events " + f[2];
        });
        line("ThrottleStop add-on", () =>
        {
            bool other, running = ThrottleStopAddon.Running(out other);
            if (!ThrottleStopAddon.Installed) return other ? "not set up; another ThrottleStop copy is running" : "not set up";
            return (running ? "running" : "set up, not running") + ", BD PROCHOT " + (ThrottleStopAddon.BdProchotOff ? "OFF" : "on")
                + (other ? "; another ThrottleStop copy is also running" : "");
        });
        line("Startup volumes", () =>
        {
            var list = MacBoot.Choices();
            return (list.Count == 0 ? "none found" : String.Join("; ", list.ConvertAll(t => t.Name + (t.File != null ? " (" + t.File + ")" : ""))))
                + (MacBoot.FirmwareReadable ? "" : " (firmware entries need administrator rights)");
        });
        line("Temperature units", () => Units.Suffix);
        string windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
        foreach (string log in new[] { System.IO.Path.Combine(System.IO.Path.GetTempPath(), "T2Control-TouchBar.log"),
            System.IO.Path.Combine(windir, @"Temp\T2Control-TouchBar.log"), System.IO.Path.Combine(windir, @"SystemTemp\T2Control-TouchBar.log") })
        {
            string[] lines;
            try
            {
                using (var stream = new System.IO.FileStream(log, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                using (var reader = new System.IO.StreamReader(stream))
                    lines = reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            }
            catch (Exception) { continue; }   // missing, or not readable without administrator rights
            s.AppendLine();
            s.AppendLine("-- " + log.Replace(System.IO.Path.GetTempPath().TrimEnd('\\'), "%TEMP%") + " (last " + Math.Min(40, lines.Length) + " lines) --");
            for (int i = Math.Max(0, lines.Length - 40); i < lines.Length; i++) s.AppendLine(lines[i]);
        }
        return s.ToString();
    }

    // Full report for Tools → Diagnostic report: system check rows, then the hardware report.
    private string FullReport(string touch)
    {
        return ChecksText(BuildChecks(touch)) + Environment.NewLine + BuildReport();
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
            Font = Theme.F(size >= 15 ? "Segoe UI Semibold" : "Segoe UI", size),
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

internal sealed partial class ControlPanel
{
    private void ShowStartupMenu(Control macos, System.Collections.Generic.List<MacBoot.Target> choices, bool canAsk)
    {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(choices.Count == 0 ? "No other startup volumes found" : "Restart once into:") { Enabled = false });
            foreach (MacBoot.Target t in choices)
            {
                MacBoot.Target target = t;
                menu.Items.Add(target.Name, null, delegate { RestartInto(target); });
            }
            if (choices.Count > 0 || MacBoot.ChangedDefault)
            {
                // Like macOS's Startup Disk: the system the Mac starts every time.
                var always = new ToolStripMenuItem("Always start from");
                foreach (MacBoot.Target t in choices)
                {
                    MacBoot.Target target = t;
                    always.DropDownItems.Add(target.Name, null, delegate
                    {
                        if (MessageBox.Show(this, "Make " + target.Name + " the startup disk?\n\nThe Mac will start it every time instead of Windows, until you choose Windows again here or in macOS's Startup Disk settings.",
                                "Startup Disk", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        RunStartupHelper("--startup-disk-set " + target.Partition.ToString("D") + (target.File != null ? " \"" + target.File + "\"" : ""));
                    });
                }
                var windows = always.DropDownItems.Add("Windows (as before)", null, delegate { RunStartupHelper("--startup-disk-windows"); });
                windows.Enabled = MacBoot.ChangedDefault;
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(always);
            }
            if (canAsk)
            {
                // Linux, other Windows installs: listed in firmware, which only an administrator can read.
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Find Linux and other systems (administrator)\u2026", null, async delegate
                {
                    try
                    {
                        string[] lines = await System.Threading.Tasks.Task.Run(() => HelperOutput.Run("--boot-entries"));
                        if (lines == null) return;   // UAC declined
                        var more = await System.Threading.Tasks.Task.Run(() => MacBoot.ReadEntries(lines));
                        if (IsDisposed) return;
                        choices.AddRange(more);
                        if (more.Count == 0) status.Text = "The firmware lists no other operating systems on this disk.";
                        ShowStartupMenu(macos, choices, false);
                    }
                    catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) status.Text = ex.Message; }
                    catch (Exception ex) { status.Text = "Could not read the startup entries: " + ex.Message; }
                });
            }
            menu.Show(macos, new Point(0, macos.Height));
    }
}

internal sealed partial class ControlPanel
{
    private void RunStartupHelper(string args)
    {
        try
        {
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, args) { UseShellExecute = true, Verb = "runas" })) { }
        }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) status.Text = ex.Message; }
    }
}
