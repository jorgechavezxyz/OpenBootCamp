using System;
using System.Drawing;
using System.Drawing.Drawing2D;

// openbootcamp's own Touch Bar icons, drawn as vectors in the style of the macOS Touch Bar:
// solid shapes and 2 px round-capped strokes on an 18 x 18 pt grid (Apple's glyph target size).
// These are original drawings, not Apple artwork. Actions without one here use the Windows glyph.
internal static class TouchBarIcons
{
    internal static bool Has(int action)
    {
        switch (action)
        {
            case TouchBarActions.BrightnessDown: case TouchBarActions.BrightnessUp: case TouchBarActions.BrightnessSlider:
            case TouchBarActions.KeyboardDown: case TouchBarActions.KeyboardUp: case TouchBarActions.KeyboardSlider:
            case TouchBarActions.VolumeDown: case TouchBarActions.VolumeUp: case TouchBarActions.VolumeSlider: case TouchBarActions.Mute:
            case TouchBarActions.PlayPause: case TouchBarActions.Previous: case TouchBarActions.Next:
            case TouchBarActions.Search: case TouchBarActions.Lock:
                return true;
        }
        return false;
    }

    // Draws the icon centred in area, size px square. Returns false when the action has no icon here.
    internal static bool Draw(Graphics g, int action, RectangleF area, float size, Color color)
    {
        if (!Has(action)) return false;
        float u = size / 18f;   // one grid unit
        float ox = area.Left + (area.Width - size) / 2, oy = area.Top + (area.Height - size) / 2;
        Func<float, float, PointF> P = (x, y) => new PointF(ox + x * u, oy + y * u);
        SmoothingMode old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(color))
        using (var pen = new Pen(color, Math.Max(1.5f, 1.1f * u))   /* 2 px at the 36 px target */ { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            switch (action)
            {
                case TouchBarActions.BrightnessDown:
                    Sun(g, brush, pen, P, u, 2.6f, 5.6f, 6.9f);
                    break;
                case TouchBarActions.BrightnessUp:
                case TouchBarActions.BrightnessSlider:
                    Sun(g, brush, pen, P, u, 3.4f, 6.0f, 8.4f);
                    break;
                case TouchBarActions.KeyboardDown:
                    KeyboardLight(g, brush, pen, P, 3);
                    break;
                case TouchBarActions.KeyboardUp:
                case TouchBarActions.KeyboardSlider:
                    KeyboardLight(g, brush, pen, P, 5);
                    break;
                case TouchBarActions.Mute:
                    Speaker(g, brush, P);
                    g.DrawLine(pen, P(12f, 6.5f), P(17f, 11.5f));
                    g.DrawLine(pen, P(17f, 6.5f), P(12f, 11.5f));
                    break;
                case TouchBarActions.VolumeDown:
                    Speaker(g, brush, P);
                    Wave(g, pen, P, u, 3.4f);
                    break;
                case TouchBarActions.VolumeUp:
                case TouchBarActions.VolumeSlider:
                    Speaker(g, brush, P);
                    Wave(g, pen, P, u, 3.4f);
                    Wave(g, pen, P, u, 6.1f);
                    Wave(g, pen, P, u, 8.8f);
                    break;
                case TouchBarActions.PlayPause:
                    g.FillPolygon(brush, new[] { P(1.5f, 4f), P(9f, 9f), P(1.5f, 14f) });
                    g.FillRectangle(brush, ox + 11f * u, oy + 4f * u, 2f * u, 10f * u);
                    g.FillRectangle(brush, ox + 15f * u, oy + 4f * u, 2f * u, 10f * u);
                    break;
                case TouchBarActions.Previous:
                    g.FillPolygon(brush, new[] { P(9f, 4.5f), P(1.5f, 9f), P(9f, 13.5f) });
                    g.FillPolygon(brush, new[] { P(16.5f, 4.5f), P(9f, 9f), P(16.5f, 13.5f) });
                    break;
                case TouchBarActions.Next:
                    g.FillPolygon(brush, new[] { P(1.5f, 4.5f), P(9f, 9f), P(1.5f, 13.5f) });
                    g.FillPolygon(brush, new[] { P(9f, 4.5f), P(16.5f, 9f), P(9f, 13.5f) });
                    break;
                case TouchBarActions.Search:
                    g.DrawEllipse(pen, ox + 2f * u, oy + 2f * u, 10f * u, 10f * u);
                    g.DrawLine(pen, P(10.8f, 10.8f), P(16f, 16f));
                    break;
                case TouchBarActions.Lock:
                    g.DrawArc(pen, ox + 5.5f * u, oy + 1.5f * u, 7f * u, 8f * u, 180, 180);
                    g.DrawLine(pen, P(5.5f, 5.5f), P(5.5f, 8.5f));
                    g.DrawLine(pen, P(12.5f, 5.5f), P(12.5f, 8.5f));
                    using (GraphicsPath body = Round(new RectangleF(ox + 3.5f * u, oy + 8f * u, 11f * u, 8.5f * u), 1.6f * u))
                        g.FillPath(brush, body);
                    break;
            }
        }
        g.SmoothingMode = old;
        return true;
    }

    private static void Sun(Graphics g, Brush brush, Pen pen, Func<float, float, PointF> P, float u, float core, float from, float to)
    {
        g.FillEllipse(brush, P(9 - core, 9 - core).X, P(9 - core, 9 - core).Y, 2 * core * u, 2 * core * u);
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
            g.DrawLine(pen, P(9 + c * from, 9 + s * from), P(9 + c * to, 9 + s * to));
        }
    }

    // Solid speaker: a small box with a cone opening to the right.
    private static void Speaker(Graphics g, Brush brush, Func<float, float, PointF> P)
    {
        g.FillPolygon(brush, new[] { P(1f, 6.5f), P(4f, 6.5f), P(8.5f, 2.5f), P(8.5f, 15.5f), P(4f, 11.5f), P(1f, 11.5f) });
    }

    private static void Wave(Graphics g, Pen pen, Func<float, float, PointF> P, float u, float r)
    {
        PointF c = P(8.5f, 9f);
        g.DrawArc(pen, c.X - r * u, c.Y - r * u, 2 * r * u, 2 * r * u, -42, 84);
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // A key with light rising from it: a rounded bar for the keyboard and rays fanning above it
    // (3 short ones for "down", 5 for "up" and the slider).
    private static void KeyboardLight(Graphics g, Brush brush, Pen pen, Func<float, float, PointF> P, int rays)
    {
        PointF a = P(4.5f, 13f), b = P(13.5f, 16f);
        using (GraphicsPath key = Rounded(new RectangleF(a.X, a.Y, b.X - a.X, b.Y - a.Y), (b.Y - a.Y) / 2))
            g.FillPath(brush, key);
        float cx = 9f, cy = 11f, inner = 3.2f, outer = rays == 3 ? 6f : 8.2f;
        for (int i = 0; i < rays; i++)
        {
            double angle = Math.PI * (rays == 3 ? 0.5 + (i - 1) * 0.3 : 0.15 + i * 0.175);
            float dx = (float)Math.Cos(angle), dy = (float)Math.Sin(angle);
            g.DrawLine(pen, P(cx - dx * inner, cy - dy * inner), P(cx - dx * outer, cy - dy * outer));
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }
}
