using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

// Preview of the Touch Bar strip. Keys can be dragged to reorder, items dropped onto a key,
// and a right-click clears a key.
internal sealed class TouchBarPreview : UiControl
{
    internal int[] Actions;
    internal int DropTarget = -1;
    internal event EventHandler LayoutChanged;
    internal event Action<int, int> ItemDropped;
    private Point down;
    private int downSlot = -1;

    internal TouchBarPreview(int[] actions)
    {
        Actions = actions;
        AllowDrop = true;
        AccessibleName = "Touch Bar layout preview";
    }

    private Rectangle Strip() { int inset = (int)S(10); return new Rectangle(inset, inset, Width - 2 * inset, Height - 2 * inset); }

    internal int SlotAt(Point client)
    {
        Rectangle strip = Strip();
        if (!strip.Contains(client)) return -1;
        return TouchBarActions.TileAt((double)(client.X - strip.Left) / strip.Width, Actions.Length);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int slot = SlotAt(e.Location);
        if (e.Button == MouseButtons.Right && slot >= 0)
        {
            Actions[slot] = 0;
            Changed();
            return;
        }
        down = e.Location;
        downSlot = e.Button == MouseButtons.Left && slot >= 0 && Actions[slot] != 0 ? slot : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (downSlot < 0 || e.Button != MouseButtons.Left) return;
        if (Math.Abs(e.X - down.X) + Math.Abs(e.Y - down.Y) < 6) return;
        int slot = downSlot;
        downSlot = -1;
        DoDragDrop("slot:" + slot, DragDropEffects.Move);
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); downSlot = -1; }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        string data = e.Data.GetData(typeof(string)) as string;
        int slot = data == null ? -1 : SlotAt(PointToClient(new Point(e.X, e.Y)));
        e.Effect = slot < 0 ? DragDropEffects.None : data.StartsWith("slot:") ? DragDropEffects.Move : DragDropEffects.Copy;
        if (slot != DropTarget) { DropTarget = slot; Invalidate(); }
    }

    protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); DropTarget = -1; Invalidate(); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        string data = e.Data.GetData(typeof(string)) as string;
        int target = SlotAt(PointToClient(new Point(e.X, e.Y)));
        DropTarget = -1;
        if (data == null || target < 0) { Invalidate(); return; }
        int value = Int32.Parse(data.Substring(5), CultureInfo.InvariantCulture);
        if (data.StartsWith("slot:"))
        {
            if (value != target)
            {
                int moved = Actions[value];
                if (value < target) Array.Copy(Actions, value + 1, Actions, value, target - value);
                else Array.Copy(Actions, target, Actions, target + 1, value - target);
                Actions[target] = moved;
            }
        }
        else
        {
            Actions[target] = value;
            if (ItemDropped != null) ItemDropped(value, target);
        }
        Changed();
    }

    private void Changed()
    {
        Invalidate();
        if (LayoutChanged != null) LayoutChanged(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float w = S(2.2f);
        Theme.FillRound(g, Color.FromArgb(14, 14, 14), new RectangleF(1, 1, Width - 3, Height - 3), S(12));
        Theme.DrawRound(g, Color.FromArgb(78, 78, 78), w, new RectangleF(w / 2 + 1, w / 2 + 1, Width - w - 3, Height - w - 3), S(12));
        ControlPanel.DrawTouchBarKeys(g, Strip(), Actions, DropTarget, false);
    }
}

internal sealed partial class ControlPanel
{
    private const int TouchBarSlots = 8;
    private const int LegacyTouchBarSlots = 6;
    private static readonly int[] SystemPreset = { 1, 3, 2, 4, 6, 5, 7, 21 };
    private static readonly int[] FunctionPreset = { 1, 8, 9, 10, 11, 12, 13, 14 };
    // Items offered in the grid, in mockup order; the last tile opens the full function-key list.
    private static readonly int[] AvailableItems = { 1, 2, 3, 4, 5, 6, 7, 20, 21, 22, 23, 24, 8, 9, 12 };
    private readonly int[] touchBarActions = (int[])SystemPreset.Clone();
    private TouchBarInput activeTouchBarInput;
    private bool touchBarLoaded;
    private bool touchBarTransferInProgress;
    private static readonly string TouchBarProfile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "TouchBar.txt");

    private void ShowTouchBarCustomizer()
    {
        string loadError = null;
        if (!touchBarLoaded && !preview)
        {
            touchBarLoaded = true;
            try { if (File.Exists(TouchBarProfile)) LoadTouchBarLayout(TouchBarProfile); }
            catch (Exception ex) { loadError = ex.Message; }
        }

        using (Form dialog = Theme.NewWindow("T2 Control — Touch Bar Customization", 720, 646))
        {
            const int M = 20, W = 680;
            var layout = (int[])touchBarActions.Clone();
            var custom = (int[])touchBarActions.Clone();
            Place(dialog, new Header("", "Touch Bar Layout"), M, 18, 300, 32);
            var tabs = Place(dialog, new Segmented("System", "F-Keys", "Custom"), M + W - 330, 14, 330, 40);
            var preview_ = Place(dialog, new TouchBarPreview(layout), M, 66, W, 76);
            Place(dialog, new Header("", "Available Items"), M, 160, W, 32);

            var tiles = new Tile[AvailableItems.Length + 1];
            for (int i = 0; i < tiles.Length; i++)
            {
                int x = M + (i % 4) * (W + 10) / 4, y = 202 + (i / 4) * 84;
                bool more = i == AvailableItems.Length;
                int action = more ? -1 : AvailableItems[i];
                string glyph = more ? "" : TouchBarActions.Glyphs[action] ?? "";
                string caption = more ? "Function Keys…" : TouchBarActions.Captions[action];
                tiles[i] = Place(dialog, new Tile(glyph, caption) { GlyphSize = 20 }, x, y, (W + 10) / 4 - 10, 76);
            }
            var hint = Place(dialog, new Caption("Click an item to add it, or drag it onto a key. Drag keys to reorder. Right-click a key to remove it.",
                9.5f, Theme.Muted), M, 538, W, 22);
            hint.TextAlign = ContentAlignment.MiddleCenter;
            var status = Place(dialog, new Caption(loadError ?? (preview ? "Layout preview. Hardware access is disabled." : ""), 9.5f, Theme.Muted), M, 560, W, 22);
            status.TextAlign = ContentAlignment.MiddleCenter;
            var reset = Place(dialog, new FlatButton("", "Reset to Default"), M, 590, 190, 42);
            var import = Place(dialog, new FlatButton("", "Import"), M + 200, 590, 120, 42);
            var export = Place(dialog, new FlatButton("", "Export"), M + 330, 590, 120, 42);
            var apply = Place(dialog, new FlatButton("", "Apply", true), M + W - 170, 590, 170, 42);
            import.Enabled = export.Enabled = apply.Enabled = !preview;

            bool switching = false;
            Action<int[]> show = values =>
            {
                Array.Copy(values, layout, TouchBarSlots);
                preview_.Invalidate();
            };
            Action selectMatchingTab = delegate
            {
                switching = true;
                tabs.SelectedIndex = SameLayout(layout, SystemPreset) ? 0 : SameLayout(layout, FunctionPreset) ? 1 : 2;
                switching = false;
            };
            tabs.SelectedChanged += delegate
            {
                if (switching) return;
                show(tabs.SelectedIndex == 0 ? SystemPreset : tabs.SelectedIndex == 1 ? FunctionPreset : custom);
            };
            preview_.LayoutChanged += delegate
            {
                Array.Copy(layout, custom, TouchBarSlots);
                selectMatchingTab();
            };
            selectMatchingTab();

            Action<int> add = action =>
            {
                int slot = Array.IndexOf(layout, 0);
                if (slot < 0)
                {
                    status.Text = "The Touch Bar is full. Drag the item onto a key to replace it, or right-click a key to clear it.";
                    return;
                }
                layout[slot] = action;
                Array.Copy(layout, custom, TouchBarSlots);
                preview_.Invalidate();
                selectMatchingTab();
                status.Text = TouchBarActions.Names[action] + " added to key " + (slot + 1) + ".";
            };

            var functionMenu = new ContextMenuStrip { BackColor = Theme.Tile, ForeColor = Theme.Text, ShowImageMargin = false };
            for (int f = 8; f <= 19; f++)
            {
                int action = f;
                functionMenu.Items.Add(TouchBarActions.Names[f], null, delegate { add(action); });
            }
            dialog.Disposed += delegate { functionMenu.Dispose(); };

            for (int i = 0; i < tiles.Length; i++)
            {
                Tile tile = tiles[i];
                int action = i == AvailableItems.Length ? -1 : AvailableItems[i];
                Point down = Point.Empty;
                bool dragged = false;
                tile.MouseDown += delegate(object s, MouseEventArgs e) { down = e.Location; dragged = false; };
                tile.MouseMove += delegate(object s, MouseEventArgs e)
                {
                    if (action < 0 || e.Button != MouseButtons.Left || dragged) return;
                    if (Math.Abs(e.X - down.X) + Math.Abs(e.Y - down.Y) < 6) return;
                    dragged = true;
                    tile.DoDragDrop("item:" + action, DragDropEffects.Copy);
                };
                tile.MouseUp += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button != MouseButtons.Left || dragged || !tile.ClientRectangle.Contains(e.Location)) return;
                    if (action < 0) functionMenu.Show(tile, new Point(0, tile.Height));
                    else add(action);
                };
            }
            preview_.ItemDropped += (action, slot) => { status.Text = TouchBarActions.Names[action] + " placed on key " + (slot + 1) + "."; };

            reset.Click += delegate
            {
                show(SystemPreset);
                Array.Copy(SystemPreset, custom, TouchBarSlots);
                selectMatchingTab();
                status.Text = "Default layout restored. Apply to use it.";
            };
            import.Click += delegate
            {
                using (var picker = new OpenFileDialog { Filter = "Touch Bar layout|*.txt", CheckFileExists = true })
                    if (picker.ShowDialog(dialog) == DialogResult.OK)
                        try
                        {
                            show(ReadTouchBarLayout(picker.FileName));
                            Array.Copy(layout, custom, TouchBarSlots);
                            selectMatchingTab();
                            status.Text = "Layout imported. Apply to use it.";
                        }
                        catch (Exception ex) { status.Text = ex.Message; }
            };
            export.Click += delegate
            {
                using (var picker = new SaveFileDialog { Filter = "Touch Bar layout|*.txt", FileName = "Touch Bar layout.txt" })
                    if (picker.ShowDialog(dialog) == DialogResult.OK)
                        try
                        {
                            SaveTouchBarLayout(picker.FileName, layout);
                            status.Text = "Layout exported.";
                        }
                        catch (Exception ex) { status.Text = ex.Message; }
            };
            apply.Click += async delegate
            {
                Array.Copy(layout, touchBarActions, TouchBarSlots);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(TouchBarProfile));
                    SaveTouchBarLayout(TouchBarProfile, touchBarActions);
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                    return;
                }
                apply.Enabled = false;
                status.Text = "Layout saved. Sending to the Touch Bar…";
                string result = await SendTouchBarLayout();
                if (!status.IsDisposed)
                {
                    status.Text = result;
                    apply.Enabled = true;
                }
            };
            Theme.ShowScaled(dialog, this);
        }
    }

    private static bool SameLayout(int[] a, int[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    private async Task<string> SendTouchBarLayout()
    {
        if (touchBarTransferInProgress)
            return "A transfer is already running.";
        string target;
        try { target = TouchBarDisplay.Find(); }
        catch (Exception ex) { return "Layout saved. " + ex.Message; }
        if (target == null)
            return "Layout saved. The custom display driver is unavailable, so the Touch Bar was not updated.";

        touchBarTransferInProgress = true;
        StopTouchBarInput();
        var actions = (int[])touchBarActions.Clone();
        try
        {
            await Task.Run(delegate
            {
                using (var bitmap = new Bitmap(TouchBarDisplay.Width, TouchBarDisplay.Height))
                {
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        graphics.Clear(Color.Black);
                        DrawTouchBarKeys(graphics, new Rectangle(0, 0, bitmap.Width, bitmap.Height), actions, -1, true);
                    }
                    TouchBarDisplay.Send(target, TouchBarDisplay.Encode(bitmap));
                }
            });
            return StartTouchBarInput(actions);
        }
        catch (Exception ex) { return ex.Message + " Check the Touch Bar driver."; }
        finally { touchBarTransferInProgress = false; }
    }

    private int[] ReadTouchBarLayout(string path)
    {
        if (new FileInfo(path).Length > 4096)
            throw new InvalidDataException("The Touch Bar layout file is too large.");
        string[] lines = File.ReadAllLines(path);
        var actions = new int[TouchBarSlots];
        if (lines.Length == LegacyTouchBarSlots)
        {
            // Older layouts listed six action names only.
            for (int i = 0; i < lines.Length; i++)
                actions[i] = Math.Max(0, Array.FindIndex(TouchBarActions.Names,
                    name => String.Equals(name, lines[i], StringComparison.OrdinalIgnoreCase)));
            return actions;
        }
        int count = lines.Length / 2;
        if (lines.Length % 2 != 0 || count < 1 || count > TouchBarSlots)
            throw new InvalidDataException("Expected up to eight labels followed by their action numbers.");
        for (int i = 0; i < count; i++)
            if (!Int32.TryParse(lines[count + i], NumberStyles.None, CultureInfo.InvariantCulture, out actions[i])
                || actions[i] < 0 || actions[i] >= TouchBarActions.Names.Length)
                throw new InvalidDataException("The layout contains an unknown action.");
        return actions;
    }

    private void LoadTouchBarLayout(string path)
    {
        Array.Copy(ReadTouchBarLayout(path), touchBarActions, TouchBarSlots);
    }

    private static void SaveTouchBarLayout(string path, int[] actions)
    {
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var lines = new string[TouchBarSlots * 2];
            for (int i = 0; i < TouchBarSlots; i++)
            {
                lines[i] = TouchBarActions.Names[actions[i]];
                lines[i + TouchBarSlots] = actions[i].ToString(CultureInfo.InvariantCulture);
            }
            File.WriteAllLines(staging, lines);
            if (File.Exists(path))
                File.Replace(staging, path, null);
            else
                File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    private string StartTouchBarInput(int[] actions)
    {
        TouchBarInput opened = null;
        try
        {
            opened = TouchBarInput.Open(position =>
            {
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (activeTouchBarInput != opened || opened == null)
                            return;
                        int slot = TouchBarActions.TileAt(position, actions.Length);
                        if (slot >= 0)
                            TouchBarActions.Press(actions[slot]);
                    });
                }
                catch (InvalidOperationException) { }
            });
            activeTouchBarInput = opened;
            return "Layout applied. Touch input enabled.";
        }
        catch (Exception ex)
        {
            return "Layout shown on the Touch Bar. " + ex.Message;
        }
    }

    private void StopTouchBarInput()
    {
        var input = activeTouchBarInput;
        activeTouchBarInput = null;
        if (input != null)
            input.Dispose();
    }

    // Draws the keys for both the on-screen preview and the frame sent to the Touch Bar.
    internal static void DrawTouchBarKeys(Graphics g, Rectangle bounds, int[] actions, int highlight, bool hardware)
    {
        if (bounds.Width < actions.Length * 6 || bounds.Height < 10)
            return;
        // Preview sizes follow the screen DPI; the hardware frame is always 2170 x 60.
        float k = hardware ? 1 : Theme.Scale;
        float gap = hardware ? 10 : 6 * k, radius = hardware ? 10 : 6 * k;
        float glyphSize = bounds.Height * (hardware ? 0.55f : 0.42f);
        using (var font = new Font("Segoe UI Semibold", bounds.Height * (hardware ? 0.36f : 0.26f), GraphicsUnit.Pixel))
        {
            for (int i = 0; i < actions.Length; i++)
            {
                float left = bounds.Left + (float)i * bounds.Width / actions.Length;
                float right = bounds.Left + (float)(i + 1) * bounds.Width / actions.Length;
                var key = new RectangleF(left + gap / 2, bounds.Top + (hardware ? 4 : 2 * k), right - left - gap, bounds.Height - (hardware ? 8 : 4 * k));
                int action = actions[i];
                if (i == highlight)
                    Theme.DrawRound(g, Theme.Accent, 2 * k, key, radius);
                if (action <= 0)
                {
                    if (!hardware)
                        Theme.DrawRound(g, Color.FromArgb(48, 48, 48), k, key, radius);
                    continue;
                }
                Theme.FillRound(g, i == highlight ? Theme.TileHover : Color.FromArgb(52, 52, 52), key, radius);
                string glyph = TouchBarActions.Glyphs[action];
                if (glyph != null)
                    Theme.Glyph(g, glyph, glyphSize, Color.White, key, false);
                else
                    TextRenderer.DrawText(g, TouchBarActions.Captions[action], font, Rectangle.Round(key), Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
