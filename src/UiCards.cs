using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("openbootcamp")]
[assembly: System.Reflection.AssemblyProduct("openbootcamp")]
[assembly: System.Reflection.AssemblyVersion("0.5.6.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.5.6.0")]

// Tools: System check: one row per piece of setup, green when it works, amber with the reason when not.
internal sealed class CheckList : Control
{
    // state ("1" ok/green, "0" attention/amber, "2" broken/red, "3" info/grey), name, detail
    internal System.Collections.Generic.List<string[]> Rows = new System.Collections.Generic.List<string[]>();
    internal string Placeholder = "";

    internal CheckList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        Font = Theme.F("Segoe UI", 10f);
    }

    // Name column width (unscaled); wider lists can show longer part names.
    internal int NameWidth = 170;
    private readonly ToolTip tip = new ToolTip();
    private int tipRow = -1;

    // The full text of a row whose detail doesn't fit.
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int row = (int)(e.Y / Theme.S(40));
        if (row == tipRow) return;
        tipRow = row;
        if (row >= 0 && row < Rows.Count) tip.SetToolTip(this, Rows[row][1] + ": " + Rows[row][2]);
        else tip.SetToolTip(this, null);
    }

    protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Window);
        using (var card = new SolidBrush(Theme.Card))
        using (GraphicsPath shape = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(8)))
            g.FillPath(card, shape);
        float pad = Theme.S(14), rowH = Theme.S(40), nameW = Theme.S(NameWidth);
        if (Rows.Count == 0)
        {
            TextRenderer.DrawText(g, Placeholder, Font, new Rectangle((int)pad, 0, Width - (int)(2 * pad), (int)rowH), Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        using (var bold = new Font(Font, FontStyle.Bold))
        using (var line = new Pen(Theme.Divider))
            for (int i = 0; i < Rows.Count; i++)
            {
                float y = i * rowH;
                string state = Rows[i][0];
                Color colour = state == "1" ? Color.FromArgb(64, 196, 110) : state == "2" ? Color.FromArgb(232, 84, 72)
                    : state == "3" ? Color.FromArgb(140, 140, 140) : Color.FromArgb(236, 168, 60);
                float d = Theme.S(9);
                using (var dot = new SolidBrush(colour))
                    g.FillEllipse(dot, pad, y + (rowH - d) / 2, d, d);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                TextRenderer.DrawText(g, Rows[i][1], Font, new Rectangle((int)(pad + d + Theme.S(10)), (int)y, (int)nameW, (int)rowH), Theme.Text, flags);
                float x = pad + d + Theme.S(10) + nameW;
                TextRenderer.DrawText(g, Rows[i][2], Font, new Rectangle((int)x, (int)y, (int)(Width - x - pad), (int)rowH), Theme.Muted, flags);
                if (i < Rows.Count - 1) g.DrawLine(line, pad, y + rowH, Width - pad, y + rowH);
            }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// A rounded surface that groups one section of the main window.
internal sealed class Card : Panel
{
    internal const int Pad = 12;

    internal Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Window;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Theme.FillRound(e.Graphics, Theme.Card, r, Theme.S(10));
        Theme.DrawRound(e.Graphics, Color.FromArgb(48, 48, 52), 1, r, Theme.S(10));
        base.OnPaint(e);
    }
}

// Top of the window: logo, name, model, and live readings as small pills.
internal sealed class Hero : UiControl
{
    private readonly Image logo;
    private readonly string model;
    private string[] stats = new string[0];

    internal Hero(string model)
    {
        this.model = model;
        Cursor = Cursors.Default;
        logo = Branding.LoadLogo();
    }

    internal void SetStats(params string[] values)
    {
        if (String.Join("|", values) == String.Join("|", stats)) return;
        stats = values;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        float size = S(40);
        if (logo != null) g.DrawImage(logo, 0, S(2), size, size);
        float x = size + S(10);
        using (var title = new Font("Segoe UI Semibold", 13f * Theme.Density))
            TextRenderer.DrawText(g, "openbootcamp", title, new Point((int)x, (int)S(1)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        using (var sub = new Font("Segoe UI", 8.5f * Theme.Density))
            TextRenderer.DrawText(g, model, sub, new Point((int)x, (int)S(26)), Theme.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Pills, right-aligned, stacked in one row.
        using (var font = new Font("Segoe UI Semibold", 8.5f * Theme.Density))
        {
            float right = Width - 1, h = S(22), top = (S(44) - h) / 2;
            for (int i = stats.Length - 1; i >= 0; i--)
            {
                if (String.IsNullOrEmpty(stats[i])) continue;
                Size m = TextRenderer.MeasureText(g, stats[i], font, Size.Empty, TextFormatFlags.NoPadding);
                float w = m.Width + S(16);
                if (right - w < x + S(110)) break;   // never overlap the name
                var pill = new RectangleF(right - w, top, w, h);
                Theme.FillRound(g, Theme.Tile, pill, h / 2);
                TextRenderer.DrawText(g, stats[i], font, Rectangle.Round(pill), Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                right -= w + S(6);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && logo != null) logo.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed partial class ControlPanel
{
    // Live readings shown as pills in the header.
    private void UpdateHero()
    {
        if (hero == null || hero.IsDisposed) return;
        string temp = lastCoolingReading != null && lastCoolingReading.Temperature.HasValue
            ? Units.Format(lastCoolingReading.Temperature.Value) : null;
        string watts = tdp != null && tdp.Available && tdp.Watts >= 0 ? tdp.Watts.ToString("N1") + " W" : null;
        PowerStatus p = SystemInformation.PowerStatus;
        string battery = p.BatteryLifePercent <= 1 && p.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery
            ? (p.PowerLineStatus == PowerLineStatus.Online ? "⚡ " : "") + (int)Math.Round(p.BatteryLifePercent * 100) + " %" : null;
        hero.SetStats(temp, watts, battery);
    }
}

internal static class Branding
{
    // The full-resolution logo (256 px PNG embedded in the exe). The exe icon's small frames
    // upscale with a light fringe around the turtle, so they are only a fallback.
    internal static Bitmap LoadLogo()
    {
        try
        {
            using (var stream = typeof(Branding).Assembly.GetManifestResourceStream("openbootcamp.logo.png"))
                if (stream != null)
                    using (var image = Image.FromStream(stream))
                        return new Bitmap(image);
        }
        catch (Exception) { }
        try { using (Icon icon = new Icon(Icon.ExtractAssociatedIcon(Application.ExecutablePath), 64, 64)) return icon.ToBitmap(); }
        catch (Exception) { return null; }
    }
}

internal static class TurtleMask
{
    // Just the white turtle, cut out of the logo: alpha follows brightness, so the dark
    // backdrop and its edge pixels disappear and nothing fringes on any background.
    internal static Bitmap Make(Bitmap logo)
    {
        if (logo == null) return null;
        var mask = new Bitmap(logo.Width, logo.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        Color back = logo.GetPixel(logo.Width / 10, logo.Height / 2);
        float floor = back.GetBrightness() + 0.08f;
        for (int y = 0; y < logo.Height; y++)
            for (int x = 0; x < logo.Width; x++)
            {
                Color c = logo.GetPixel(x, y);
                float v = (c.GetBrightness() - floor) / (1 - floor);
                int a = (int)(Math.Max(0, Math.Min(1, v)) * c.A);
                mask.SetPixel(x, y, Color.FromArgb(a, 255, 255, 255));
            }
        // Crop to the turtle itself so it can be scaled to fill the key.
        int left = mask.Width, top = mask.Height, right = -1, bottom = -1;
        for (int y = 0; y < mask.Height; y++)
            for (int x = 0; x < mask.Width; x++)
                if (mask.GetPixel(x, y).A > 8)
                {
                    if (x < left) left = x; if (x > right) right = x;
                    if (y < top) top = y; if (y > bottom) bottom = y;
                }
        if (right < left) return mask;
        Bitmap cropped = mask.Clone(new Rectangle(left, top, right - left + 1, bottom - top + 1), mask.PixelFormat);
        mask.Dispose();
        return cropped;
    }
}

internal sealed partial class ControlPanel
{
    private void RestartInto(MacBoot.Target target)
    {
        if (MessageBox.Show(this, "Restart into " + target.Name + " now?\n\nSave your work first. The Mac starts it once; Windows stays the default startup disk.",
                "Startup Disk", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        string args = "--restart-macos " + target.Partition.ToString("D") + (target.File != null ? " \"" + target.File + "\"" : "");
        try
        {
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, args)
                { UseShellExecute = true, Verb = "runas" })) { }
        }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) status.Text = ex.Message; }   // 1223 = UAC canceled
    }
}

internal sealed partial class ControlPanel
{
    // Tools → System check: the setup pieces the main window does not already show.
    // Rows are { "1" or "0", name, detail }.
    private System.Collections.Generic.List<string[]> BuildChecks(string touchBar)
    {
        var rows = new System.Collections.Generic.List<string[]>();
        Action<bool, string, string> add = (ok, name, detail) => rows.Add(new[] { ok ? "1" : "0", name, detail });
        MacModel mm = MacModels.Current;
        add(coolingSupported, "Mac model", coolingSupported ? mm.Name : "Not a Mac: fan, power and charge features need Apple hardware");

        bool service = false;
        try { using (var sc = new System.ServiceProcess.ServiceController(TouchBarService.Name)) service = sc.Status == System.ServiceProcess.ServiceControllerStatus.Running; }
        catch (Exception) { }
        add(service, "Background service", service ? "Running" : "Not running: power limits, charge limit and the lock-screen Touch Bar need it");

        PowerState p = PowerClient.Get();
        add(p.Available, "CPU power control", p.Available ? MacModels.Power.Name : (p.Error ?? "Unavailable"));
        if (p.Available)
        {
            double[] fw = PowerClient.Firmware();
            if (fw != null && fw[0] > 0)
            {
                bool limiting = fw[0] < p.Pl1 - 0.5 || (fw[1] > 0 && fw[1] < p.Pl2 - 0.5);
                add(!limiting, "Firmware limit", fw[0].ToString("0") + " / " + (fw[1] > 0 ? fw[1].ToString("0") : "-") + " W: "
                    + (limiting ? "below openbootcamp's, so the firmware is holding the CPU back" : "above openbootcamp's, not limiting"));
            }
            if (fw != null)
                add(fw[2] == 0, "BD PROCHOT", fw[2] == 0 ? "No external throttling since startup"
                    : "The Mac has forced the CPU to slow down (battery, charger or temperature protection)");
        }

        bool mfc = MfcSmc.Available();
        bool pawn = !CoolingHardware.DriverMissing() && CoolingHardware.FindModule() != null;
        FanDriverHealth.Driver blocked = null;
        if (!mfc && !pawn)
            foreach (FanDriverHealth.Driver d in FanDriverHealth.Check()) if (d.Blocked) { blocked = d; break; }
        add(mfc || pawn, "Fan driver", mfc ? "Macs Fan Control SMC driver" : pawn ? "PawnIO (reading fans needs administrator rights)"
            : blocked != null ? "Blocked by Windows: " + blocked.Name + " is " + blocked.Reason.Replace("Windows blocked the driver", "blocked") + ". Fans use Apple's automatic control."
            : "None: rerun the installer with the fan control driver ticked");
        if ((SystemInformation.PowerStatus.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0)
        {
            bool charge = ChargeLimit.DriverInstalled();
            add(charge, "Charge limit", charge ? "Available" : "Needs the Macs Fan Control driver");
        }

        if (mm.TouchBar || touchBar != null)
        {
            bool driverless = false;
            if (touchBar == null)
                try
                {
                    foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01"))
                        driverless |= d.DriverInfPath == null || d.ProblemCode == 28;
                }
                catch (Exception) { }
            add(touchBar != null, "Touch Bar", touchBar ?? (driverless
                ? "No driver, so the Touch Bar is black. Run Touch Bar setup, or reinstall Boot Camp's Touch Bar driver for Apple's own bar (the service also tries to restore Apple's driver on its own)."
                : "Apple driver: run Touch Bar setup for custom layouts"));
        }

        MacBoot.Target mac = MacBoot.Find();
        add(mac != null, "macOS", mac != null ? "Found on partition " + mac.Number : "Not installed");
        return rows;
    }

    private string ChecksText(System.Collections.Generic.IEnumerable<string[]> rows)
    {
        var s = new System.Text.StringBuilder();
        s.AppendLine("openbootcamp " + Application.ProductVersion + " on " + FriendlyModel(model));
        foreach (string[] r in rows)
            s.AppendLine((r[0] == "1" ? "OK  " : "--  ") + r[1].PadRight(20) + r[2]);
        if (fanControlStop != null) s.AppendLine("Fan details skipped: fan control is running.");
        else try
        {
            foreach (string detail in CoolingHardware.ReadFanDetails().Split('\n'))
                if (detail.Trim().Length > 0) s.AppendLine("    " + detail.Trim());
        }
        catch (Exception ex) { s.AppendLine("Fan details unavailable: " + ex.Message); }
        return s.ToString();
    }
}
internal sealed partial class ControlPanel
{
    // Once per app start (so at sign-in), a quiet look for a newer release. It only shows a
    // notification; installing still goes through "Check for updates", where the user confirms.
    private void CheckForUpdatesQuietly()
    {
        // The window may never get a handle when the app starts in the tray: post to the UI thread's
        // context instead of BeginInvoke, which would throw and lose the notice.
        System.Threading.SynchronizationContext ui = System.Threading.SynchronizationContext.Current;
        var thread = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(60000);   // let sign-in and the network settle
            for (int attempt = 0; attempt < 3 && !quitting; attempt++)
            {
                UpdateCheck.Result r = UpdateCheck.Run();
                if (r.Error == null)
                {
                    if (!r.Newer) return;
                    try
                    {
                        Action show = delegate
                        {
                            if (trayIcon != null)
                                trayIcon.ShowBalloonTip(15000, "openbootcamp " + r.Latest.ToString(3) + " is available",
                                    "You have " + UpdateCheck.Current.ToString(3) + ". Open openbootcamp and choose Check for updates to install it.",
                                    ToolTipIcon.Info);
                        };
                        if (ui != null) ui.Post(_ => { if (!IsDisposed) show(); }, null);
                        else BeginInvoke(show);
                    }
                    catch (InvalidOperationException) { }   // window closed
                    return;
                }
                TouchBarLog.Write("Update check at startup: " + r.Error);
                for (int i = 0; i < 600 && !quitting; i++) System.Threading.Thread.Sleep(1000);   // offline or rate-limited: try again later
            }
        }) { IsBackground = true, Name = "Update check at startup", Priority = System.Threading.ThreadPriority.BelowNormal };
        thread.Start();
    }

    // Shows a notification when the service has restarted a failed Wi-Fi adapter.
    private void ListenForWifiRecovery()
    {
        var thread = new System.Threading.Thread(() =>
        {
            System.Threading.EventWaitHandle recovered = null;
            while (!quitting)
            {
                if (recovered == null)
                {
                    // The service creates the event; it may start after the app.
                    if (!System.Threading.EventWaitHandle.TryOpenExisting(WifiRecovery.RecoveredName,
                            System.Security.AccessControl.EventWaitHandleRights.Synchronize, out recovered))
                    { System.Threading.Thread.Sleep(30000); continue; }
                }
                if (!recovered.WaitOne(60000)) continue;
                string[] result;
                try
                {
                    // Not an old result left from earlier (another user's session saw it, or the app just started).
                    if (DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(WifiRecovery.ResultPath) > TimeSpan.FromMinutes(5)) continue;
                    result = System.IO.File.ReadAllText(WifiRecovery.ResultPath).Split('\n');
                }
                catch (Exception) { continue; }
                bool ok = result[0] == "ok", busy = result[0] == "busy";
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (trayIcon != null)
                            trayIcon.ShowBalloonTip(10000, busy ? "Fixing Wi-Fi" : ok ? "Wi-Fi fixed" : "Wi-Fi problem",
                                "The Wi-Fi driver stopped responding (driver timeout). " + (result.Length > 1 ? result[1] : ""),
                                ok || busy ? ToolTipIcon.Info : ToolTipIcon.Warning);
                    });
                }
                catch (InvalidOperationException) { return; }   // window closed
            }
        }) { IsBackground = true, Name = "Wi-Fi recovery notices" };
        thread.Start();
    }
}
