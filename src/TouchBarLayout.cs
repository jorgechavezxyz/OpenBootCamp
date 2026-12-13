using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

// One key on the Touch Bar. Width is relative: 1 is a normal key, 0.5 to 4 in half steps.
internal sealed class TouchBarKey
{
    internal const float MinWidth = 0.5f, MaxWidth = 4f;
    internal int Action;
    internal float Width = 1;
    internal string Label;       // optional caption that replaces the default
    internal string Argument;    // program or address for Open, key combination for Shortcut

    internal TouchBarKey(int action) { Action = action; }

    internal TouchBarKey Clone()
    {
        return new TouchBarKey(Action) { Width = Width, Label = Label, Argument = Argument };
    }

    internal static List<TouchBarKey> List(params int[] actions)
    {
        var keys = new List<TouchBarKey>(actions.Length);
        foreach (int action in actions)
            keys.Add(new TouchBarKey(action));
        return keys;
    }

    internal static List<TouchBarKey> Copy(IList<TouchBarKey> keys)
    {
        var copy = new List<TouchBarKey>(keys.Count);
        foreach (TouchBarKey key in keys)
            copy.Add(key.Clone());
        return copy;
    }

    internal static bool Same(IList<TouchBarKey> a, IList<TouchBarKey> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Action != b[i].Action || a[i].Width != b[i].Width || a[i].Label != b[i].Label || a[i].Argument != b[i].Argument)
                return false;
        return true;
    }

    internal string Caption
    {
        get { return String.IsNullOrEmpty(Label) ? TouchBarActions.Captions[Action] : Label; }
    }
}

// The saved Touch Bar setup: the standard layer, the layer shown while Fn is held,
// and optional standard layers for specific programs (keyed by lower-case file name).
internal sealed class TouchBarLayout
{
    internal const int MaxKeys = 16;
    internal const string Header = "# T2 Control Touch Bar layout 2";
    internal List<TouchBarKey> Main;
    internal List<TouchBarKey> Fn;
    internal readonly SortedDictionary<string, List<TouchBarKey>> Apps = new SortedDictionary<string, List<TouchBarKey>>(StringComparer.OrdinalIgnoreCase);
    internal bool PartialUpdates;

    internal static readonly int[] SystemPreset = { TouchBarActions.Esc, TouchBarActions.BrightnessSlider, TouchBarActions.KeyboardSlider, TouchBarActions.VolumeSlider,
        TouchBarActions.Mute, TouchBarActions.Previous, TouchBarActions.PlayPause, TouchBarActions.Next, TouchBarActions.App };
    internal static readonly int[] FunctionPreset = { 1, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19 };

    internal static TouchBarLayout Default()
    {
        var layout = new TouchBarLayout { Main = TouchBarKey.List(SystemPreset), Fn = TouchBarKey.List(FunctionPreset) };
        if (!KeyboardLightWorks()) layout.Main.RemoveAll(k => k.Action == TouchBarActions.KeyboardSlider);
        if (MacModels.PhysicalEscape)
        {
            // 16-inch 2019 and 13-inch 2020 have a real esc key: macOS leaves it off the Touch Bar.
            layout.Main.RemoveAll(k => k.Action == TouchBarActions.Esc);
            layout.Fn.RemoveAll(k => k.Action == TouchBarActions.Esc);
        }
        return layout;
    }

    internal TouchBarLayout Clone()
    {
        var copy = new TouchBarLayout { Main = TouchBarKey.Copy(Main), Fn = TouchBarKey.Copy(Fn), PartialUpdates = PartialUpdates };
        foreach (KeyValuePair<string, List<TouchBarKey>> app in Apps)
            copy.Apps[app.Key] = TouchBarKey.Copy(app.Value);
        return copy;
    }

    // The keys shown for a program (null = no program) and Fn state.
    internal List<TouchBarKey> KeysFor(string program, bool fn)
    {
        if (fn) return Fn;
        List<TouchBarKey> keys;
        if (program != null && Apps.TryGetValue(program, out keys))
            return keys;
        return Main;
    }

    // Programs whose keys open something: shown to the user before an imported layout is used.
    internal List<string> LaunchTargets()
    {
        var targets = new List<string>();
        Action<List<TouchBarKey>> collect = keys =>
        {
            foreach (TouchBarKey key in keys)
                if ((key.Action == TouchBarActions.Open || key.Action == TouchBarActions.Website) && !String.IsNullOrEmpty(key.Argument) && !targets.Contains(key.Argument))
                    targets.Add(key.Argument);
        };
        collect(Main);
        collect(Fn);
        foreach (List<TouchBarKey> keys in Apps.Values)
            collect(keys);
        return targets;
    }

    // ───────────── File format ─────────────
    // Version 2: a header line, then sections "[main]", "[fn]", "[app name.exe]" and "[options]".
    // Each key line is: action name TAB width TAB label TAB argument (trailing fields optional).
    // Version 1 files (six names, or up to eight names followed by their numbers) are still read.

    internal static TouchBarLayout Read(string path)
    {
        if (new FileInfo(path).Length > 256 * 1024)
            throw new InvalidDataException("The Touch Bar layout file is too large.");
        TouchBarLayout layout = Parse(File.ReadAllLines(path, Encoding.UTF8));
        AddKeyboardSlider(layout);
        return layout;
    }

    private static bool KeyboardLightWorks()
    {
        try { return KeyboardBacklight.Available; } catch (Exception) { return false; }
    }

    // A main row still exactly as the default was before the keyboard brightness slider existed
    // (with or without esc) gets it, next to screen brightness as on macOS. Edited rows are left alone.
    private static void AddKeyboardSlider(TouchBarLayout layout)
    {
        if (layout.Main == null) return;
        int[] old = { TouchBarActions.Esc, TouchBarActions.BrightnessSlider, TouchBarActions.VolumeSlider,
            TouchBarActions.Mute, TouchBarActions.Previous, TouchBarActions.PlayPause, TouchBarActions.Next, TouchBarActions.App };
        int skip = layout.Main.Count == old.Length - 1 ? 1 : 0;   // the physical-esc variant
        if (layout.Main.Count != old.Length - skip) return;
        for (int i = 0; i < layout.Main.Count; i++)
        {
            TouchBarKey k = layout.Main[i];
            if (k.Action != old[i + skip] || !String.IsNullOrEmpty(k.Label) || !String.IsNullOrEmpty(k.Argument)) return;
        }
        if (!KeyboardLightWorks()) return;
        int at = layout.Main.FindIndex(k => k.Action == TouchBarActions.BrightnessSlider) + 1;
        layout.Main.Insert(at, TouchBarKey.List(new[] { TouchBarActions.KeyboardSlider })[0]);
    }

    internal static TouchBarLayout Parse(string[] lines)
    {
        if (lines.Length > 0 && lines[0].StartsWith("# T2 Control Touch Bar layout", StringComparison.Ordinal))
            return ParseVersion2(lines);
        TouchBarLayout layout = Default();
        layout.Main = ParseVersion1(lines);
        return layout;
    }

    private static List<TouchBarKey> ParseVersion1(string[] lines)
    {
        var keys = new List<TouchBarKey>();
        // Six lines are either six names (the first format) or three names and their numbers.
        bool numbered = lines.Length == 6;
        for (int i = 3; numbered && i < 6; i++)
        {
            int ignored;
            numbered = Int32.TryParse(lines[i], NumberStyles.None, CultureInfo.InvariantCulture, out ignored);
        }
        if (lines.Length == 6 && !numbered)
        {
            foreach (string line in lines)
                keys.Add(new TouchBarKey(Math.Max(0, TouchBarActions.Find(line))));
            return keys;
        }
        int count = lines.Length / 2;
        if (lines.Length % 2 != 0 || count < 1 || count > MaxKeys)
            throw new InvalidDataException("This is not a T2 Control Touch Bar layout.");
        for (int i = 0; i < count; i++)
        {
            int action;
            if (!Int32.TryParse(lines[count + i], NumberStyles.None, CultureInfo.InvariantCulture, out action)
                || action < 0 || action > TouchBarActions.LegacyLast)
                throw new InvalidDataException("The layout contains an unknown action.");
            keys.Add(new TouchBarKey(action));
        }
        return keys;
    }

    private static TouchBarLayout ParseVersion2(string[] lines)
    {
        var layout = new TouchBarLayout();
        List<TouchBarKey> section = null;
        bool options = false;
        for (int n = 1; n < lines.Length; n++)
        {
            string line = lines[n];
            if (line.Trim().Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                continue;
            if (line.StartsWith("[", StringComparison.Ordinal) && line.TrimEnd().EndsWith("]", StringComparison.Ordinal))
            {
                string name = line.Trim().Substring(1, line.Trim().Length - 2).Trim();
                options = name == "options";
                section = null;
                if (name == "main") section = layout.Main = new List<TouchBarKey>();
                else if (name == "fn") section = layout.Fn = new List<TouchBarKey>();
                else if (name.StartsWith("app ", StringComparison.Ordinal))
                {
                    string program = ProgramName(name.Substring(4));
                    if (program == null)
                        throw new InvalidDataException("Line " + (n + 1) + ": invalid program name.");
                    section = layout.Apps[program] = new List<TouchBarKey>();
                }
                else if (!options)
                    throw new InvalidDataException("Line " + (n + 1) + ": unknown section " + name + ".");
                continue;
            }
            string[] fields = line.Split(new[] { '\t' }, 4);
            if (options)
            {
                if (fields[0] == "partial")
                    layout.PartialUpdates = fields.Length > 1 && fields[1].Trim() == "1";
                continue;
            }
            if (section == null)
                throw new InvalidDataException("Line " + (n + 1) + ": key outside a section.");
            if (section.Count >= MaxKeys)
                throw new InvalidDataException("A layer can have at most " + MaxKeys + " keys.");
            int action = TouchBarActions.Find(fields[0].Trim());
            if (action < 0)
                throw new InvalidDataException("Line " + (n + 1) + ": unknown action \"" + fields[0].Trim() + "\".");
            var key = new TouchBarKey(action);
            float width;
            if (fields.Length > 1 && fields[1].Trim().Length > 0)
            {
                if (!Single.TryParse(fields[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out width))
                    throw new InvalidDataException("Line " + (n + 1) + ": invalid key width.");
                key.Width = ClampWidth(width);
            }
            if (fields.Length > 2 && fields[2].Length > 0) key.Label = Limit(fields[2], 24);
            if (fields.Length > 3 && fields[3].Length > 0) key.Argument = Limit(fields[3], 1024);
            section.Add(key);
        }
        if (layout.Main == null) layout.Main = TouchBarKey.List(SystemPreset);
        if (layout.Fn == null) layout.Fn = TouchBarKey.List(FunctionPreset);
        return layout;
    }

    internal void Save(string path)
    {
        var lines = new List<string> { Header, "[main]" };
        Write(lines, Main);
        lines.Add("[fn]");
        Write(lines, Fn);
        foreach (KeyValuePair<string, List<TouchBarKey>> app in Apps)
        {
            lines.Add("[app " + app.Key + "]");
            Write(lines, app.Value);
        }
        lines.Add("[options]");
        lines.Add("partial\t" + (PartialUpdates ? "1" : "0"));

        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(staging, lines, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(staging, path, null);
            else
                File.Move(staging, path);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    private static void Write(List<string> lines, List<TouchBarKey> keys)
    {
        foreach (TouchBarKey key in keys)
            lines.Add(TouchBarActions.Names[key.Action] + "\t" + key.Width.ToString(CultureInfo.InvariantCulture)
                + "\t" + Clean(key.Label) + "\t" + Clean(key.Argument));
    }

    private static string Clean(string value)
    {
        return value == null ? "" : value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }

    private static string Limit(string value, int length)
    {
        return value.Length > length ? value.Substring(0, length) : value;
    }

    internal static float ClampWidth(float width)
    {
        if (Single.IsNaN(width)) return 1;
        return Math.Max(TouchBarKey.MinWidth, Math.Min(TouchBarKey.MaxWidth, (float)Math.Round(width * 2) / 2));
    }

    // "Notepad.EXE" -> "notepad.exe"; null when it is not a plain file name.
    internal static string ProgramName(string value)
    {
        if (value == null) return null;
        string name = value.Trim();
        if (name.Length == 0 || name.Length > 128 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOf(']') >= 0)
            return null;
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name += ".exe";
        return name.ToLowerInvariant();
    }

    // ───────────── Geometry ─────────────

    // A leading esc key is 64 pt of the 1085 pt bar, followed by a 16 pt gap, as on macOS, so it
    // does not jump when the Fn layer replaces the normal one. Its cell includes the gap (touches
    // there still hit esc); the renderer draws the key over the first 64 pt only.
    internal static readonly double EscKey = 128.0 / TouchBarDisplay.Width, EscGap = 32.0 / TouchBarDisplay.Width, EscShare = EscKey + EscGap;   // 64 + 16 pt

    // Left edges of each key and the right edge of the last, from 0 to 1.
    internal static double[] Edges(IList<TouchBarKey> keys)
    {
        var edges = new double[keys.Count + 1];
        if (keys.Count == 0) return edges;
        int first = 0;
        double start = 0;
        if (keys.Count > 1 && keys[0].Action == TouchBarActions.Esc) { start = Math.Min(0.5, EscKey * keys[0].Width + EscGap); first = 1; edges[1] = start; }
        double total = 0;
        for (int i = first; i < keys.Count; i++) total += keys[i].Width;
        double x = start;
        for (int i = first; i < keys.Count; i++)
        {
            edges[i] = x;
            x += total > 0 ? (1 - start) * keys[i].Width / total : 0;
        }
        edges[keys.Count] = 1;
        return edges;
    }

    internal static RectangleF[] Cells(RectangleF strip, IList<TouchBarKey> keys)
    {
        var cells = new RectangleF[keys.Count];
        double[] e = Edges(keys);
        for (int i = 0; i < keys.Count; i++)
        {
            float l = strip.Left + (float)(strip.Width * e[i]), r = strip.Left + (float)(strip.Width * e[i + 1]);
            cells[i] = new RectangleF(l, strip.Top, r - l, strip.Height);
        }
        return cells;
    }

    // Key index under a horizontal position from 0 (left edge) to 1 (right edge), or -1.
    internal static int KeyAt(IList<TouchBarKey> keys, double position)
    {
        if (keys == null || keys.Count == 0 || Double.IsNaN(position) || position < 0 || position > 1)
            return -1;
        double[] e = Edges(keys);
        for (int i = 0; i < keys.Count; i++)
            if (position < e[i + 1]) return i;
        return keys.Count - 1;
    }

    // Position (0..1) of a key's left and right edges.
    internal static void Span(IList<TouchBarKey> keys, int index, out double left, out double right)
    {
        double[] e = Edges(keys);
        left = e[index];
        right = e[index + 1];
    }
}

// What the Touch Bar shows besides the keys themselves.
internal sealed class TouchBarState
{
    internal int Pressed = -1;          // key drawn pressed
    internal int Highlight = -1;        // key outlined (drop target in the editor)
    internal int InsertBefore = -1;     // insertion marker before this key (Count = after the last key)
    internal int SliderAction;          // non-zero while a slider is being dragged
    internal float SliderLevel;         // 0..1
    internal int Expanded = -1;         // slider key opened as a compact slider (Control Strip style)
    internal bool FnLayer;              // the keys come from the Fn layer
    internal float Open = 1;            // slider panel opening animation, 0..1
    internal float PressAmount = 1;     // pressed key's fade-in, 0..1
    internal int Released = -1;         // key fading back after release
    internal float ReleaseAmount;       // its remaining highlight, 1..0
}

internal static class TouchBarRenderer
{
    private static readonly Color KeyFill = Color.FromArgb(52, 52, 52);
    private static readonly Color KeyPressed = Color.FromArgb(112, 112, 112);

    // Draws a layer. For the hardware frame (2170 x 60) sizes are in device pixels;
    // for the editor preview they follow the screen DPI.
    internal static void Draw(Graphics g, Rectangle bounds, IList<TouchBarKey> keys, TouchBarState state, bool hardware)
    {
        if (bounds.Width < 20 || bounds.Height < 10)
            return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float k = hardware ? 1 : Theme.Scale;
        // macOS geometry (macOS UI Kit, Touch Bar page; 1 pt = 2 px): keys are the full 30 pt height
        // with a 6 pt corner radius. Everything scales with the bar height so the preview matches.
        float h0 = bounds.Height;
        float gap = h0 * 0.1f, radius = h0 * 0.2f;   // gap: approximation (not in the kit)
        float inset = 0;
        RectangleF[] cells = TouchBarLayout.Cells(bounds, keys);
        // Neighbouring system controls join into one Control Strip panel: no gaps, 2.5 pt black
        // dividers, rounded only at the panel's ends (macOS UI Kit, Control Strip).
        int[] run = new int[keys.Count];   // run start index for grouped keys, else -1
        for (int i = 0; i < keys.Count; i++)
            run[i] = !StripKey(keys[i]) ? -1 : i > 0 && run[i - 1] >= 0 ? run[i - 1] : (i + 1 < keys.Count && StripKey(keys[i + 1]) ? i : -1);
        using (var font = new Font("Segoe UI", bounds.Height * 0.5f, GraphicsUnit.Pixel))
        {
            for (int i = 0; i < keys.Count; i++)
            {
                RectangleF cell = cells[i];
                var key = new RectangleF(cell.Left + gap / 2, cell.Top + inset, Math.Max(1, cell.Width - gap), cell.Height - 2 * inset);
                TouchBarKey item = keys[i];
                if (i == 0 && keys.Count > 1 && item.Action == TouchBarActions.Esc)
                    key = new RectangleF(cell.Left, cell.Top, Math.Min(cell.Width, bounds.Width * (float)TouchBarLayout.EscKey * item.Width), cell.Height);
                if (run[i] >= 0)
                {
                    int a = run[i], b = a;
                    while (b + 1 < keys.Count && run[b + 1] == a) b++;
                    var panel = new RectangleF(cells[a].Left + gap / 2, cell.Top, cells[b].Right - cells[a].Left - gap, cell.Height);
                    float l = i == a ? panel.Left : cell.Left, r = i == b ? panel.Right : cell.Right;
                    key = new RectangleF(l, cell.Top, r - l, cell.Height);
                    bool down = state != null && state.Pressed == i;
                    float amt = state == null ? 0 : down ? state.PressAmount : state.Released == i ? state.ReleaseAmount : 0;
                    using (GraphicsPath path = RoundPath(panel, radius))
                    {
                        using (Region clip = g.Clip)
                        {
                            g.SetClip(path, CombineMode.Intersect);
                            DrawKey(g, key, 0, amt, state != null && state.Highlight == i, k);
                            g.Clip = clip;
                        }
                    }
                    if (i > a)
                        using (var divider = new SolidBrush(Color.Black))
                            g.FillRectangle(divider, cell.Left - h0 * 2.5f / 60, cell.Top, h0 * 5 / 60, cell.Height);
                    try { DrawContent(g, key, item, font, hardware); }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Key draw failed: " + ex.Message); }
                    if (state != null && state.Highlight == i)
                        Theme.DrawRound(g, Theme.Accent, 2 * k, key, i == a || i == b ? radius : 0);
                    continue;
                }
                bool pressed = state != null && state.Pressed == i;
                float amount = state == null ? 0 : pressed ? state.PressAmount : state.Released == i ? state.ReleaseAmount : 0;
                bool highlight = state != null && state.Highlight == i;
                TouchBarKind kind = TouchBarActions.Kind(item.Action);
                if (highlight)
                    Theme.DrawRound(g, Theme.Accent, 2 * k, key, radius);
                if (kind == TouchBarKind.Blank)
                {
                    if (!hardware)
                        using (var pen = new Pen(Color.FromArgb(70, 70, 70), k) { DashStyle = DashStyle.Dash })
                            g.DrawRectangle(pen, key.X, key.Y, key.Width, key.Height);
                    continue;
                }
                bool fkey = item.Action >= TouchBarActions.F1 && item.Action <= TouchBarActions.F12 && String.IsNullOrEmpty(item.Label);
                if (fkey)
                    DrawKey(g, key, radius, amount, highlight, k, FKeyIdle);
                else if (kind != TouchBarKind.Widget)
                    DrawKey(g, key, radius, amount, highlight, k);
                try { DrawContent(g, key, item, font, hardware); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Key draw failed: " + ex.Message); }   // one bad key must not stop the bar
            }
            if (!hardware && state != null && state.InsertBefore >= 0 && keys.Count > 0)
            {
                float x = state.InsertBefore >= keys.Count ? cells[keys.Count - 1].Right - 1 : cells[state.InsertBefore].Left;
                using (var brush = new SolidBrush(Theme.Accent))
                    g.FillRectangle(brush, x - 1.5f * k, bounds.Top, 3 * k, bounds.Height);
            }
            if (state != null && state.Expanded >= 0 && state.Expanded < keys.Count
                && TouchBarActions.Kind(keys[state.Expanded].Action) == TouchBarKind.Slider)
                DrawSliderPanel(g, bounds, keys, state, hardware, radius);
        }
    }

    // macOS UI Kit button styles: Normal #373737, Push Down #505050, Active #626262.
    private static readonly Color KeyIdle = Color.FromArgb(0x37, 0x37, 0x37), KeyDown = Color.FromArgb(0x50, 0x50, 0x50);
    private static readonly Color KeyActive = Color.FromArgb(0x62, 0x62, 0x62);
    private static readonly Color FKeyIdle = KeyIdle;   // the kit has no separate F-key colour

    private static void DrawKey(Graphics g, RectangleF key, float radius, float pressed, bool highlight, float k)
    {
        DrawKey(g, key, radius, pressed, highlight, k, KeyIdle);
    }

    private static void DrawKey(Graphics g, RectangleF key, float radius, float pressed, bool highlight, float k, Color baseColor)
    {
        Color idle = highlight ? KeyActive : baseColor;
        Color down = baseColor == KeyIdle ? KeyDown : Color.FromArgb(Math.Min(255, baseColor.R + 50), Math.Min(255, baseColor.G + 50), Math.Min(255, baseColor.B + 50));
        pressed = Math.Max(0, Math.Min(1, pressed));
        Theme.FillRound(g, Color.FromArgb(
            (int)(idle.R + (down.R - idle.R) * pressed),
            (int)(idle.G + (down.G - idle.G) * pressed),
            (int)(idle.B + (down.B - idle.B) * pressed)), key, radius);
    }

    // ───────────── Compact slider (Control Strip style) ─────────────
    // A slider key opens into a short slider over its neighbours: a close button, the icon and a
    // thin track with a round knob. The host uses the same geometry for hit testing.

    internal static void SliderPanel(RectangleF bounds, IList<TouchBarKey> keys, int index, bool hardware,
        out RectangleF panel, out RectangleF close, out RectangleF track)
    {
        SliderPanel(bounds, keys, index, hardware, 1, out panel, out close, out track);
    }

    // open (0..1) grows the panel out of the tapped key. The panel always covers whole keys,
    // so no half-hidden key edges show beside it.
    internal static void SliderPanel(RectangleF bounds, IList<TouchBarKey> keys, int index, bool hardware, float open,
        out RectangleF panel, out RectangleF close, out RectangleF track)
    {
        float k = hardware ? 1 : Theme.Scale, h = bounds.Height;
        RectangleF[] cells = TouchBarLayout.Cells(bounds, keys);
        float want = Math.Min(bounds.Width, Math.Max(h * 10, bounds.Width * 0.34f));
        float center = cells[index].Left + cells[index].Width / 2;
        float l = Math.Max(bounds.Left, Math.Min(bounds.Right - want, center - want / 2)), r = l + want;
        float left = cells[index].Left, right = cells[index].Right;
        foreach (RectangleF c in cells)
        {
            if (c.Right > l + 1 && c.Left < left) left = c.Left;
            if (c.Left < r - 1 && c.Right > right) right = c.Right;
        }
        open = Math.Max(0, Math.Min(1, open));
        left = cells[index].Left + (left - cells[index].Left) * open;
        right = cells[index].Right + (right - cells[index].Right) * open;
        panel = new RectangleF(left, bounds.Top, right - left, h);
        close = new RectangleF(left, bounds.Top, h * 64 / 30f, h);   // kit: Close is 64 x 30 pt
        float trackLeft = close.Right + h * 1.3f, trackRight = panel.Right - h * 0.5f;
        track = new RectangleF(trackLeft, bounds.Top, Math.Max(1, trackRight - trackLeft), h);
    }

    // Level (0..1) for a horizontal position within the track.
    internal static float LevelAt(RectangleF track, float x)
    {
        return Math.Max(0, Math.Min(1, (x - track.Left) / track.Width));
    }

    private static void DrawSliderPanel(Graphics g, Rectangle bounds, IList<TouchBarKey> keys, TouchBarState state, bool hardware, float radius)
    {
        RectangleF panel, close, track;
        SliderPanel(bounds, keys, state.Expanded, hardware, state.Open, out panel, out close, out track);
        float k = hardware ? 1 : Theme.Scale, h = bounds.Height;
        if (state.Open < 1)
        {
            // The keys the panel will cover fade out while it grows (and back in while it shrinks).
            RectangleF full, c2, t2;
            SliderPanel(bounds, keys, state.Expanded, hardware, 1, out full, out c2, out t2);
            using (var veil = new SolidBrush(Color.FromArgb((int)(255 * Math.Max(0, Math.Min(1, state.Open))), Color.Black)))
                g.FillRectangle(veil, full.X, full.Y, full.Width, full.Height);
        }
        using (var black = new SolidBrush(Color.Black))
            g.FillRectangle(black, panel.X, panel.Y, panel.Width, panel.Height);
        if (state.Open < 1 && track.Width < h) return;   // still opening: just the growing panel
        g.SetClip(panel);
        // Kit "Close" system button: grey key, 22 pt light-grey circle, 12 pt black cross.
        DrawKey(g, close, radius, 0, false, k);
        float disc = h * 22 / 30f;
        using (var circle = new SolidBrush(Color.FromArgb(0xB3, 0xB3, 0xB3)))
            g.FillEllipse(circle, close.Left + (close.Width - disc) / 2, close.Top + (close.Height - disc) / 2, disc, disc);
        Theme.Glyph(g, "\uE711", h * 12 / 30f, Color.Black, close, false);
        int action = keys[state.Expanded].Action;
        var icon = new RectangleF(close.Right + h * 0.1f, panel.Top, h * 0.85f, h);
        if (!TouchBarIcons.Draw(g, action, icon, h * 0.66f, Color.White))
            Theme.Glyph(g, TouchBarActions.Glyphs[action], h * 0.55f, Color.FromArgb(235, 235, 235), icon, false);

        float level = Math.Max(0, Math.Min(1, state.SliderLevel));
        float thickness = h * 4 / 30f, cy = panel.Top + h / 2;   // kit: 4 pt track
        var rail = new RectangleF(track.Left, cy - thickness / 2, track.Width, thickness);
        Theme.FillRound(g, Color.FromArgb(0x73, 0x73, 0x73), rail, thickness / 2);   // kit: #737373
        float x = track.Left + track.Width * level;
        Theme.FillRound(g, Color.White, new RectangleF(rail.Left, rail.Top, Math.Max(thickness, x - rail.Left), thickness), thickness / 2);
        // Kit knob: white 30 x 30 pt square with a 6 pt radius, centred on the level.
        float knob = h;
        Theme.FillRound(g, state.SliderAction != 0 ? Color.FromArgb(230, 230, 230) : Color.White,
            new RectangleF(x - knob / 2, panel.Top, knob, knob), h * 0.2f);
        g.ResetClip();
    }

    // Controls that macOS keeps in the Control Strip.
    private static bool StripKey(TouchBarKey key)
    {
        if (!String.IsNullOrEmpty(key.Label)) return false;
        switch (key.Action)
        {
            case TouchBarActions.BrightnessDown: case TouchBarActions.BrightnessUp: case TouchBarActions.BrightnessSlider:
            case TouchBarActions.KeyboardDown: case TouchBarActions.KeyboardUp: case TouchBarActions.KeyboardSlider:
            case TouchBarActions.VolumeDown: case TouchBarActions.VolumeUp: case TouchBarActions.VolumeSlider: case TouchBarActions.Mute:
                return true;
        }
        return false;
    }

    private static GraphicsPath RoundPath(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // Battery widget: a small cell that fills with the charge, green while charging, red when low.
    private static void DrawBattery(Graphics g, RectangleF key, Font font)
    {
        PowerStatus status = SystemInformation.PowerStatus;
        if (status.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery || status.BatteryLifePercent > 1)
        {
            TextRenderer.DrawText(g, "—", font, Rectangle.Round(key), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        float level = status.BatteryLifePercent;
        bool charging = status.PowerLineStatus == PowerLineStatus.Online;
        string text = ((int)Math.Round(level * 100)).ToString(CultureInfo.CurrentCulture) + "%";
        Size measured = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
        float h = key.Height * 0.4f, w = h * 2.1f, gap = key.Height * 0.18f;
        float total = w + h * 0.18f + gap + measured.Width;
        float left = key.Left + Math.Max(0, (key.Width - total) / 2), cy = key.Top + key.Height / 2;
        var body = new RectangleF(left, cy - h / 2, w, h);
        float line = Math.Max(1.5f, h * 0.09f);
        Theme.DrawRound(g, Color.FromArgb(220, 255, 255, 255), line, body, h * 0.22f);
        using (var nub = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
            g.FillRectangle(nub, body.Right + line * 0.5f, cy - h * 0.18f, h * 0.14f, h * 0.36f);
        Color fill = charging ? Color.FromArgb(52, 199, 89) : level <= 0.2f ? Color.FromArgb(255, 69, 58) : Color.White;
        float pad = line * 1.6f;
        var inner = new RectangleF(body.X + pad, body.Y + pad, Math.Max(0.5f, (body.Width - 2 * pad) * level), body.Height - 2 * pad);
        Theme.FillRound(g, fill, inner, h * 0.12f);
        TextRenderer.DrawText(g, text, font, Rectangle.Round(new RectangleF(body.Right + h * 0.18f + gap, key.Top, measured.Width + 4, key.Height)), Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    // The turtle, from the exe icon, for the openbootcamp key.
    private static readonly Bitmap AppLogo = LoadLogo();
    internal static Image Logo { get { return AppLogo; } }
    private static Bitmap LoadLogo() { return Branding.LoadLogo(); }
    private static readonly Bitmap Turtle = TurtleMask.Make(AppLogo);

    private static void DrawContent(Graphics g, RectangleF key, TouchBarKey item, Font font, bool hardware)
    {
        int action = item.Action;
        if (action == TouchBarActions.Battery) { DrawBattery(g, key, font); return; }
        if (action == TouchBarActions.Website)
        {
            // The site's icon; with a label, icon and label side by side when they fit.
            float s = key.Height * 0.56f;
            bool label = !String.IsNullOrEmpty(item.Label);
            Size m = label ? TextRenderer.MeasureText(g, item.Label, font, Size.Empty, TextFormatFlags.NoPadding) : Size.Empty;
            bool pair = label && s * 1.6f + m.Width < key.Width;
            float left = pair ? key.Left + (key.Width - (s * 1.35f + m.Width)) / 2 : key.Left + (key.Width - s) / 2;
            var spot = new RectangleF(left, key.Top + (key.Height - s) / 2, s, s);
            bool drew = SiteIcons.Draw(g, item.Argument, spot);
            if (!drew && !pair)
            {
                if (label) TextRenderer.DrawText(g, item.Label, font, Rectangle.Round(key), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                else Theme.Glyph(g, "\uE774", key.Height * 0.45f, Color.White, key, false);
                return;
            }
            if (!drew) Theme.Glyph(g, "\uE774", s * 0.8f, Color.White, spot, false);
            if (pair)
                TextRenderer.DrawText(g, item.Label, font, Rectangle.Round(new RectangleF(spot.Right + s * 0.35f, key.Top, m.Width + 4, key.Height)), Color.White,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }
        if (action == TouchBarActions.App && String.IsNullOrEmpty(item.Label) && AppLogo != null)
        {
            // A normal key with the white turtle, so it matches the rest of the bar.
            float pad = key.Height * 0.12f, boxW = key.Width - 2 * pad, boxH = key.Height - 2 * pad;
            float scale = Math.Min(boxW / Turtle.Width, boxH / Turtle.Height);
            float tw = Turtle.Width * scale, th = Turtle.Height * scale;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SetClip(key);
            lock (Turtle) g.DrawImage(Turtle, key.Left + (key.Width - tw) / 2, key.Top + (key.Height - th) / 2, tw, th);
            g.ResetClip();
            return;
        }
        string text = null;
        if (action == TouchBarActions.Clock)
            text = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
        else if (action == TouchBarActions.Battery)
            text = BatteryText();
        else if (!String.IsNullOrEmpty(item.Label) || TouchBarActions.Glyphs[action] == null)
            text = item.Caption;

        string glyph = TouchBarActions.Glyphs[action];
        float glyphSize = key.Height * 0.6f * TouchBarActions.GlyphScale(action);   // HIG target glyph: 18 of 30 pt
        if (text == null)
        {
            if (TouchBarIcons.Draw(g, action, key, key.Height * 0.66f, Color.White)) return;   // drawn shapes fill ~16 of 18 units
            Theme.Glyph(g, glyph, glyphSize, Color.White, key, false);
            return;
        }
        // Glyph and text side by side when the key is wide enough, else the text alone.
        Size measured = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
        bool both = glyph != null && measured.Width + key.Height * 1.1f < key.Width && action != TouchBarActions.Clock;
        RectangleF textArea = key;
        if (both)
        {
            float total = key.Height * 0.8f + measured.Width;
            float left = key.Left + (key.Width - total) / 2;
            Theme.Glyph(g, glyph, glyphSize * 0.85f, Color.White, new RectangleF(left, key.Top, key.Height * 0.7f, key.Height), false);
            textArea = new RectangleF(left + key.Height * 0.8f, key.Top, measured.Width + 2, key.Height);
        }
        // F1-F12 and esc: one short word, drawn as large as the key height allows.
        if (!both && String.IsNullOrEmpty(item.Label) && (action == TouchBarActions.Esc || (action >= TouchBarActions.F1 && action <= TouchBarActions.F12)))
        {
            float px = key.Height * (action == TouchBarActions.Esc ? 0.5f : 13 / 30f);   // kit: esc 15 pt, small label 13 pt
            using (var big = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                while (px > 8 && TextRenderer.MeasureText(g, text, big, Size.Empty, TextFormatFlags.NoPadding).Width > key.Width - key.Height * 0.4f)
                    px -= 1;
                using (var fit = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, text, fit, Rectangle.Round(key), Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            return;
        }        TextRenderer.DrawText(g, text, font, Rectangle.Round(textArea), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
            | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private static string BatteryText()
    {
        PowerStatus status = SystemInformation.PowerStatus;
        if (status.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery || status.BatteryLifePercent > 1)
            return "—";
        string percent = ((int)Math.Round(status.BatteryLifePercent * 100)).ToString(CultureInfo.CurrentCulture) + "%";
        return status.PowerLineStatus == PowerLineStatus.Online ? percent + " ⚡" : percent;
    }

}

// Developer check: openbootcamp.exe --render-touch-bar out.png [layout file]
// Saves the hardware frame (2170 x 60) in several states, stacked, to look at the rendering.
internal static class TouchBarSnapshot
{
    internal static int Run(string[] args)
    {
        TouchBarLayout layout = args.Length > 2 ? TouchBarLayout.Read(args[2]) : TouchBarLayout.Default();
        var rows = new List<Tuple<IList<TouchBarKey>, TouchBarState>>();
        rows.Add(Tuple.Create((IList<TouchBarKey>)layout.Main, new TouchBarState()));
        rows.Add(Tuple.Create((IList<TouchBarKey>)layout.Main, new TouchBarState { Pressed = 3 }));
        for (int i = 0; i < layout.Main.Count; i++)
            if (TouchBarActions.Kind(layout.Main[i].Action) == TouchBarKind.Slider)
                { rows.Add(Tuple.Create((IList<TouchBarKey>)layout.Main, new TouchBarState { Expanded = i, SliderLevel = 0.6f, Open = 0.5f })); rows.Add(Tuple.Create((IList<TouchBarKey>)layout.Main, new TouchBarState { Expanded = i, SliderLevel = 0.6f })); }
        rows.Add(Tuple.Create((IList<TouchBarKey>)layout.Fn, new TouchBarState { FnLayer = true }));
        var everyKey = new List<TouchBarKey>();
        for (int a = 1; a < TouchBarActions.Names.Length && everyKey.Count < 16; a++)
            if (TouchBarActions.Glyphs[a] != null) everyKey.Add(new TouchBarKey(a));
        rows.Add(Tuple.Create((IList<TouchBarKey>)everyKey, new TouchBarState()));
        using (var sheet = new Bitmap(TouchBarDisplay.Width, rows.Count * 72))
        {
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(45, 45, 45));
                for (int i = 0; i < rows.Count; i++)
                    using (var frame = new Bitmap(TouchBarDisplay.Width, 60))
                    {
                        using (Graphics f = Graphics.FromImage(frame))
                        {
                            f.Clear(Color.Black);
                            TouchBarRenderer.Draw(f, new Rectangle(0, 0, TouchBarDisplay.Width, 60), rows[i].Item1, rows[i].Item2, true);
                        }
                        g.DrawImage(frame, 0, i * 72 + 6);
                    }
            }
            sheet.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
        }
        return 0;
    }
}
