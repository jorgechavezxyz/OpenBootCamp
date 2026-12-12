using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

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
            ? lastCoolingReading.Temperature.Value.ToString("N0") + " °C" : null;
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
    private void RestartInMacOS()
    {
        if (MessageBox.Show(this, "Restart into macOS now?\n\nSave your work first. The Mac starts macOS once; Windows stays the default startup disk.",
                "Restart in macOS", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--restart-macos")
                { UseShellExecute = true, Verb = "runas" })) { }
        }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) status.Text = ex.Message; }   // 1223 = UAC canceled
    }
}

internal sealed partial class ControlPanel
{
    // Tools → Status: one line per feature, saying whether it works and, if not, why.
    private string BuildStatus()
    {
        var s = new System.Text.StringBuilder();
        Action<bool, string, string> line = (ok, name, detail) =>
            s.AppendLine((ok ? "  OK   " : "  --   ") + name.PadRight(18) + detail);
        s.AppendLine("openbootcamp " + Application.ProductVersion + " on " + FriendlyModel(model));
        s.AppendLine();
        MacModel mm = MacModels.Current;
        line(coolingSupported, "Mac model", coolingSupported ? mm.Name + (mm.Cpu != null ? ", " + mm.Cpu.Name + " CPU" : "") + (mm.T2 ? ", T2" : "") : "not a Mac: fan, power and charge features need Apple hardware");

        bool service = false;
        try { using (var sc = new System.ServiceProcess.ServiceController(TouchBarService.Name)) service = sc.Status == System.ServiceProcess.ServiceControllerStatus.Running; }
        catch (Exception) { }
        line(service, "Background service", service ? "running" : "not running: power limits, charge limit and lock-screen Touch Bar need it");

        PowerState p = PowerClient.Get();
        line(p.Available, "CPU power limits", p.Available
            ? "sustained " + p.Pl1.ToString("0") + " W, burst " + p.Pl2.ToString("0") + " W" + (p.Watts >= 0 ? ", drawing " + p.Watts.ToString("0.0") + " W now" : "")
            : (p.Error ?? "unavailable"));

        bool mfc = MfcSmc.Available();
        bool pawn = !CoolingHardware.DriverMissing() && CoolingHardware.FindModule() != null;
        line(mfc || pawn, "Fan driver", mfc ? "Macs Fan Control SMC driver (no administrator rights needed)"
            : pawn ? "PawnIO (reading fans needs administrator rights)" : "none: install Macs Fan Control 1.5.16 from the installer, or set up PawnIO");
        if (mfc || pawn)
        {
            try
            {
                CoolingReading r = CoolingHardware.ReadCooling();
                line(true, r.Speeds.Length == 1 ? "Fan" : "Fans", String.Join(" / ", Array.ConvertAll(r.Speeds, v => v.ToString("N0"))) + " RPM"
                    + (r.Temperature.HasValue ? ", CPU " + r.Temperature.Value.ToString("N0") + " °C" : ""));
                foreach (string detail in CoolingHardware.ReadFanDetails().Split('\n'))
                    if (detail.Trim().Length > 0) s.AppendLine("                         " + detail.Trim());
            }
            catch (Exception ex) { line(false, "Fans", ex.Message); }
        }

        if (!ChargeLimit.DriverInstalled()) line(false, "Charge limit", "needs the Macs Fan Control driver");
        else
            try { line(true, "Charge limit", PowerClient.Charge(0) + " %"); }
            catch (Exception ex) { line(false, "Charge limit", ex.Message); }

        line(touchBarPath != null, "Touch Bar display", touchBarPath != null ? "Windows drivers (custom layouts)" : "Apple driver: custom layouts need Touch Bar setup");
        if (touchBarHost != null) line(true, "Touch Bar", touchBarHost.Status + (touchBarHost.FnSupported ? " Fn key tracked." : " Fn key not reported."));

        MacBoot.Target mac = MacBoot.Find();
        line(mac != null, "macOS", mac != null ? "found on partition " + mac.Number + ": Restart in macOS available" : "not installed");
        return s.ToString();
    }
}

internal sealed partial class ControlPanel
{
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
                try { result = System.IO.File.ReadAllText(WifiRecovery.ResultPath).Split('\n'); }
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
