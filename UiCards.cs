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
        using (var title = new Font("Segoe UI Semibold", 13f))
            TextRenderer.DrawText(g, "openbootcamp", title, new Point((int)x, (int)S(1)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        using (var sub = new Font("Segoe UI", 8.5f))
            TextRenderer.DrawText(g, model, sub, new Point((int)x, (int)S(26)), Theme.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Pills, right-aligned, stacked in one row.
        using (var font = new Font("Segoe UI Semibold", 8.5f))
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
        return mask;
    }
}
