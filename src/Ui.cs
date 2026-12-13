using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Shared look for the redesigned T2 Control windows: dark Windows 11 style cards,
// icon tiles with a blue selection ring, flat sliders and check boxes.
//
// DPI: the process is system-DPI aware. Layout code uses 96-DPI units and each window is
// scaled once with ScaleForm. Painting code passes fixed sizes through S(). Point-sized fonts
// already follow the system DPI.
internal static class Theme
{
    internal static readonly Color Window = Color.FromArgb(22, 22, 24);
    internal static readonly Color Card = Color.FromArgb(34, 34, 37);
    internal static readonly Color Tile = Color.FromArgb(46, 46, 50);
    internal static readonly Color TileHover = Color.FromArgb(58, 58, 63);
    internal static readonly Color Border = Color.FromArgb(62, 62, 62);
    internal static readonly Color Divider = Color.FromArgb(52, 52, 52);
    internal static readonly Color Accent = Color.FromArgb(56, 160, 245);
    internal static readonly Color Text = Color.FromArgb(242, 242, 242);
    internal static readonly Color Muted = Color.FromArgb(170, 170, 170);
    internal static readonly Color Track = Color.FromArgb(90, 90, 90);
    internal static readonly Color Red = Color.FromArgb(232, 64, 72);
    internal const string IconFont = "Segoe MDL2 Assets";

    private static float scale;

    // Call before any window is created.
    internal static void EnableDpiAwareness()
    {
        try { SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { }
    }

    // Shared fonts: controls keep their Font for life and never dispose it, so creating one per
    // control leaked a GDI font handle each time a dialog opened.
    private static readonly System.Collections.Generic.Dictionary<string, Font> fonts = new System.Collections.Generic.Dictionary<string, Font>();
    internal static Font F(string family, float size)
    {
        string key = family + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        lock (fonts)
        {
            Font font;
            if (!fonts.TryGetValue(key, out font)) fonts[key] = font = new Font(family, size * Density);
            return font;
        }
    }

    // Compact density (like G-Helper): everything is drawn at this fraction of the Windows
    // default size, text included, so the window takes less of the screen at high scaling.
    internal const float Density = 0.8f;

    internal static float Scale
    {
        get
        {
            if (scale <= 0)
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    scale = Math.Max(1f, g.DpiX / 96f) * Density;
            return scale;
        }
    }

    internal static float S(float value) { return value * Scale; }
    internal static int Si(int value) { return (int)Math.Round(value * Scale); }

    // Scales a window laid out in 96-DPI units to the current DPI. Call once, before showing it.
    internal static void ScaleForm(Form form)
    {
        if (Scale == 1f)
            return;
        form.AutoScaleMode = AutoScaleMode.None;
        form.Scale(new SizeF(Scale, Scale));
    }

    internal static DialogResult ShowScaled(Form form, IWin32Window owner)
    {
        ScaleForm(form);
        return form.ShowDialog(owner);
    }

    // For the older table-based dialogs (Audio, Startup Disk, Trackpad). Their auto-sized buttons
    // already grow with the point-sized font, so only the window, table padding and fixed rows scale.
    internal static DialogResult ShowLegacy(Form form, IWin32Window owner)
    {
        DarkTitle(form);
        try { form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        form.AutoScaleMode = AutoScaleMode.None;
        if (Scale != 1f)
        {
            form.ClientSize = new Size(Si(form.ClientSize.Width), Si(form.ClientSize.Height));
            ScaleTables(form);
        }
        return form.ShowDialog(owner);
    }

    private static void ScaleTables(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            var table = child as TableLayoutPanel;
            if (table != null)
            {
                Padding p = table.Padding;
                table.Padding = new Padding(Si(p.Left), Si(p.Top), Si(p.Right), Si(p.Bottom));
                foreach (RowStyle row in table.RowStyles)
                    if (row.SizeType == SizeType.Absolute) row.Height = S(row.Height);
                foreach (ColumnStyle column in table.ColumnStyles)
                    if (column.SizeType == SizeType.Absolute) column.Width = S(column.Width);
            }
            ScaleTables(child);
        }
    }

    internal static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void FillRound(Graphics g, Color color, RectangleF r, float radius)
    {
        using (var path = Round(r, radius))
        using (var brush = new SolidBrush(color))
            g.FillPath(brush, path);
    }

    internal static void DrawRound(Graphics g, Color color, float width, RectangleF r, float radius)
    {
        using (var path = Round(r, radius))
        using (var pen = new Pen(color, width))
            g.DrawPath(pen, path);
    }

    // size is in 96-DPI pixels unless scaled is false (used for the fixed-size Touch Bar frame).
    internal static void Glyph(Graphics g, string glyph, float size, Color color, RectangleF r, bool scaled = true)
    {
        using (var font = new Font(IconFont, scaled ? S(size) : size, GraphicsUnit.Pixel))
            TextRenderer.DrawText(g, glyph, font, Rectangle.Round(r), color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    // Dark title bar on Windows 10 1809+ and Windows 11; rounded corners on Windows 11.
    internal static void DarkTitle(Form form)
    {
        form.HandleCreated += delegate
        {
            int on = 1;
            try
            {
                if (DwmSetWindowAttribute(form.Handle, 20, ref on, 4) != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref on, 4);
                int round = 2;
                DwmSetWindowAttribute(form.Handle, 33, ref round, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        };
    }

    internal static Form NewWindow(string title, int width, int height)
    {
        var form = new Form
        {
            Text = title, ClientSize = new Size(width, height), FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false, StartPosition = FormStartPosition.CenterParent, BackColor = Window,
            ForeColor = Text, Font = Theme.F("Segoe UI", 10), AutoScaleMode = AutoScaleMode.None,
            ShowInTaskbar = false
        };
        DarkTitle(form);
        try { form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        return form;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
}

internal class UiControl : Control
{
    protected bool hover;
    protected bool pressed;

    internal UiControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Cursor = Cursors.Hand;
    }

    protected static float S(float value) { return Theme.S(value); }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected Graphics Prepare(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        return g;
    }
}

// Section title with a leading icon, plus an optional right-aligned detail.
internal sealed class Header : UiControl
{
    internal string Glyph;
    internal string Detail = "";
    internal float DetailSize = 10.5f;

    internal Header(string glyph, string title)
    {
        Glyph = glyph;
        Text = title;
        Cursor = Cursors.Default;
        Font = Theme.F("Segoe UI Semibold", 12.5f);
        Height = 30;
    }

    internal void SetDetail(string detail)
    {
        if (detail == Detail) return;
        Detail = detail;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        int x = 0;
        if (!String.IsNullOrEmpty(Glyph))
        {
            Theme.Glyph(g, Glyph, 18, Theme.Text, new RectangleF(0, 0, S(26), Height));
            x = (int)S(34);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        using (var font = new Font("Segoe UI", DetailSize * Theme.Density))
            TextRenderer.DrawText(g, Detail, font, new Rectangle(0, 0, Width, Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
    }
}

// Icon over caption, selectable with a blue ring (Silent / Balanced / Turbo …).
internal sealed class Tile : UiControl
{
    internal string Glyph;
    private bool selected;
    internal float GlyphSize = 22;
    internal Image Picture;   // drawn instead of the glyph when set

    internal Tile(string glyph, string caption)
    {
        Glyph = glyph;
        Text = caption;
        Font = Theme.F("Segoe UI", 10.5f);
        AccessibleRole = AccessibleRole.RadioButton;
        AccessibleName = caption;
    }

    internal bool Selected
    {
        get { return selected; }
        set { if (selected != value) { selected = value; Invalidate(); } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float radius = S(7);
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        Color fill = !Enabled ? Theme.Card : pressed ? Theme.Tile : hover ? Theme.TileHover : Theme.Tile;
        Theme.FillRound(g, fill, r, radius);
        if (selected)
        {
            float w = S(2.4f);
            Theme.FillRound(g, Color.FromArgb(22, Theme.Accent), r, radius);
            Theme.DrawRound(g, Theme.Accent, w, new RectangleF(w / 2 + 1, w / 2 + 1, Width - w - 3, Height - w - 3), radius);
        }
        Color text = Enabled ? Theme.Text : Theme.Muted;
        int glyphHeight = (int)(Height * 0.5f);
        if (Picture != null)
        {
            float s = Math.Min(glyphHeight * 1.25f, Width);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            lock (Picture)             g.DrawImage(Picture, (Width - s) / 2, Height * 0.12f + (glyphHeight - s) / 2, s, s);
        }
        else
            Theme.Glyph(g, Glyph, GlyphSize, text, new RectangleF(0, Height * 0.12f, Width, glyphHeight));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(2, (int)(Height * 0.55f), Width - 4, (int)(Height * 0.38f)), text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

// Flat button with an optional leading icon; Primary draws the blue outline.
internal sealed class FlatButton : UiControl
{
    internal string Glyph;
    internal bool Primary;
    private string unavailable;
    private static readonly ToolTip Tips = new ToolTip { InitialDelay = 200, AutoPopDelay = 15000 };

    // Greyed out but still hoverable and clickable: hovering shows why, clicking explains it.
    // (A disabled control would show neither.)
    internal string Unavailable
    {
        get { return unavailable; }
        set
        {
            if (unavailable == value) return;
            unavailable = value;
            Tips.SetToolTip(this, value);
            Cursor = value == null ? Cursors.Hand : Cursors.Help;
            Invalidate();
        }
    }

    protected override void OnClick(EventArgs e)
    {
        if (unavailable != null)
        {
            MessageBox.Show(FindForm(), unavailable, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        base.OnClick(e);
    }

    internal FlatButton(string glyph, string text, bool primary = false)
    {
        Glyph = glyph;
        Text = text;
        Primary = primary;
        Font = Theme.F("Segoe UI", 10.5f);
        Height = 40;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float radius = S(6);
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        bool on = Enabled && unavailable == null;
        Color fill = !on ? Theme.Card : pressed ? Theme.Tile : hover ? Theme.TileHover : Theme.Tile;
        Theme.FillRound(g, fill, r, radius);
        if (Primary && on)
        {
            float w = S(2.2f);
            Theme.DrawRound(g, Theme.Accent, w, new RectangleF(w / 2 + 1, w / 2 + 1, Width - w - 3, Height - w - 3), radius);
        }
        else if (Focused)
            Theme.DrawRound(g, Color.FromArgb(150, 255, 255, 255), S(1.2f), new RectangleF(2, 2, Width - 5, Height - 5), radius);
        Color text = on ? Theme.Text : Color.FromArgb(120, 120, 120);
        Size size = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
        bool icon = !String.IsNullOrEmpty(Glyph);
        float iconWidth = S(22), iconGap = S(30);
        int total = size.Width + (icon ? (int)iconGap : 0);
        float x = (Width - total) / 2f;
        if (icon)
        {
            Theme.Glyph(g, Glyph, 17, text, new RectangleF(x, 0, iconWidth, Height));
            x += iconGap;
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle((int)x, 0, size.Width + 4, Height), text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            OnClick(EventArgs.Empty);
        base.OnKeyDown(e);
    }
}

// Horizontal slider. ValueChanged fires while dragging; Committed fires on release or keypress.
internal sealed class Slider : UiControl
{
    private int value;
    internal int Minimum;
    internal int Maximum = 100;
    internal int Step = 1;
    private bool dragging;
    internal event EventHandler ValueChanged;
    internal event EventHandler Committed;

    internal Slider()
    {
        Height = 28;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
    }

    internal int Value
    {
        get { return value; }
        set
        {
            int v = Math.Max(Minimum, Math.Min(Maximum, value));
            if (Step > 1) v = Minimum + (int)Math.Round((double)(v - Minimum) / Step) * Step;
            if (v == this.value) return;
            this.value = v;
            AccessibleDescription = v.ToString();
            Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    private float Fraction { get { return Maximum == Minimum ? 0 : (float)(value - Minimum) / (Maximum - Minimum); } }
    private float TrackLeft { get { return S(9); } }
    private float TrackWidth { get { return Width - 2 * S(9); } }

    private void SetFromX(int x)
    {
        Value = Minimum + (int)Math.Round((x - TrackLeft) / TrackWidth * (Maximum - Minimum));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled) return;
        Focus();
        dragging = true;
        SetFromX(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging) SetFromX(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!dragging) return;
        dragging = false;
        if (Committed != null) Committed(this, EventArgs.Empty);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int delta = e.KeyCode == Keys.Left || e.KeyCode == Keys.Down ? -Step : e.KeyCode == Keys.Right || e.KeyCode == Keys.Up ? Step : 0;
        if (delta == 0) return;
        Value += delta;
        if (Committed != null) Committed(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float cy = Height / 2f, left = TrackLeft, width = TrackWidth;
        float x = left + width * Fraction;
        float track = S(5), thumb = S(9);
        Color accent = Enabled ? Theme.Accent : Theme.Track;
        Theme.FillRound(g, Theme.Track, new RectangleF(left, cy - track / 2, width, track), track / 2);
        Theme.FillRound(g, accent, new RectangleF(left, cy - track / 2, x - left, track), track / 2);
        if (Step > 1 && Maximum > Minimum)
            using (var tick = new SolidBrush(Color.FromArgb(150, 150, 150)))
                for (int v = Minimum; v <= Maximum; v += Step)
                {
                    float tx = left + width * (v - Minimum) / (Maximum - Minimum);
                    g.FillEllipse(tick, tx - S(1.5f), cy + S(7), S(3), S(3));
                }
        using (var brush = new SolidBrush(accent))
            g.FillEllipse(brush, x - thumb, cy - thumb, 2 * thumb, 2 * thumb);
        if (Focused)
            using (var pen = new Pen(Color.FromArgb(120, 255, 255, 255), S(1.5f)))
                g.DrawEllipse(pen, x - thumb - S(2), cy - thumb - S(2), 2 * thumb + S(4), 2 * thumb + S(4));
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// Square check box with a blue checked state.
internal sealed class Check : UiControl
{
    private bool isChecked;
    internal event EventHandler CheckedChanged;

    internal Check(string text)
    {
        Text = text;
        Font = Theme.F("Segoe UI", 10.5f);
        Height = 30;
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        AccessibleName = text;
    }

    internal bool Checked
    {
        get { return isChecked; }
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            Invalidate();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        if (Enabled) Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) Checked = !Checked;
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float size = S(22), radius = S(4);
        var box = new RectangleF(S(2), (Height - size) / 2f, size, size);
        if (isChecked)
        {
            // Disabled but ticked: same tick, dimmed, so the saved choice still shows.
            Theme.FillRound(g, Enabled ? Theme.Accent : Color.FromArgb(70, Theme.Accent), box, radius);
            Theme.Glyph(g, "", 13, Enabled ? Color.White : Color.FromArgb(150, 255, 255, 255), box);
        }
        else
        {
            Theme.FillRound(g, Theme.Tile, box, radius);
            Theme.DrawRound(g, hover ? Color.FromArgb(140, 140, 140) : Color.FromArgb(105, 105, 105), S(1.2f), box, radius);
        }
        if (Focused)
            Theme.DrawRound(g, Color.FromArgb(150, 255, 255, 255), S(1.2f), RectangleF.Inflate(box, S(3), S(3)), radius + S(2));
        int textLeft = (int)S(36);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, 0, Width - textLeft, Height), Enabled ? Theme.Text : Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

// Row of tabs; the selected one gets the blue outline (System / F-Keys / Custom).
internal sealed class Segmented : UiControl
{
    private readonly string[] options;
    private int selected;
    private int hot = -1;
    internal event EventHandler SelectedChanged;

    internal Segmented(params string[] options)
    {
        this.options = options;
        Font = Theme.F("Segoe UI", 10.5f);
        Height = 38;
        TabStop = true;
    }

    internal int SelectedIndex
    {
        get { return selected; }
        set
        {
            if (selected == value) return;
            selected = value;
            Invalidate();
            if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
        }
    }

    private int At(int x) { return Math.Max(0, Math.Min(options.Length - 1, x * options.Length / Math.Max(1, Width))); }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = At(e.X); if (h != hot) { hot = h; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (e.Button == MouseButtons.Left) SelectedIndex = At(e.X); }
    protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left && selected > 0) SelectedIndex = selected - 1;
        if (e.KeyCode == Keys.Right && selected < options.Length - 1) SelectedIndex = selected + 1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float radius = S(6), w = S(2.2f);
        for (int i = 0; i < options.Length; i++)
        {
            float left = (float)i * Width / options.Length, right = (float)(i + 1) * Width / options.Length;
            var r = new RectangleF(left + 1, 1, right - left - S(4), Height - 3);
            Theme.FillRound(g, i == hot ? Theme.TileHover : Theme.Tile, r, radius);
            if (i == selected)
            {
                Theme.FillRound(g, Color.FromArgb(22, Theme.Accent), r, radius);
                Theme.DrawRound(g, Theme.Accent, w, new RectangleF(r.X + w / 2, r.Y + w / 2, r.Width - w, r.Height - w), radius);
            }
            TextRenderer.DrawText(g, options[i], Font, Rectangle.Round(r), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}

// Plain text label that paints on the parent background.
internal sealed class Caption : Label
{
    internal Caption(string text, float size = 10.5f, Color? color = null, bool bold = false)
    {
        Text = text;
        AutoSize = false;
        BackColor = Color.Transparent;
        ForeColor = color ?? Theme.Text;
        Font = Theme.F(bold ? "Segoe UI Semibold" : "Segoe UI", size);
        TextAlign = ContentAlignment.MiddleLeft;
        UseMnemonic = false;
        AutoEllipsis = true;
    }
}

internal static class Dark
{
    // Dark combo box that matches the flat controls.
    internal static ComboBox Combo(params string[] items)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Tile, ForeColor = Theme.Text, Font = Theme.F("Segoe UI", 10.5f),
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Theme.Si(26)
        };
        combo.Items.AddRange(items);
        combo.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var brush = new SolidBrush(hot ? Theme.Accent : Theme.Tile))
                e.Graphics.FillRectangle(brush, e.Bounds);
            int pad = Theme.Si(6);
            TextRenderer.DrawText(e.Graphics, combo.Items[e.Index].ToString(), combo.Font,
                new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad, e.Bounds.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        };
        return combo;
    }
}
