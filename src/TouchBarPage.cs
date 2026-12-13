using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Editor preview of one Touch Bar layer. Click selects a key, dragging reorders keys,
// items from the grid can be dropped onto a key (replace) or between keys (insert),
// right-click opens the key menu, Delete removes and Ctrl+arrows move the selected key.
internal sealed class TouchBarPreview : UiControl
{
    internal List<TouchBarKey> Keys;
    internal int Selected = -1;
    internal event EventHandler LayoutChanged;
    internal event EventHandler SelectionChanged;
    internal event Action<int, Point> MenuRequested;
    internal event Action<int> ItemDropped;          // index of the key that received a new item
    internal event Action<string> Message;
    private int dropReplace = -1, dropInsert = -1;
    private Point down;
    private int downKey = -1;

    internal TouchBarPreview(List<TouchBarKey> keys)
    {
        Keys = keys;
        AllowDrop = true;
        TabStop = true;
        AccessibleName = "Touch Bar layout preview";
        AccessibleRole = AccessibleRole.List;
    }

    private Rectangle Strip() { int inset = (int)S(10); return new Rectangle(inset, inset, Width - 2 * inset, Height - 2 * inset); }

    private double Position(Point client)
    {
        Rectangle strip = Strip();
        return (double)(client.X - strip.Left) / Math.Max(1, strip.Width);
    }

    internal int KeyAt(Point client)
    {
        if (!Strip().Contains(client)) return -1;
        return TouchBarLayout.KeyAt(Keys, Position(client));
    }

    internal void Select(int index)
    {
        index = Keys.Count == 0 ? -1 : Math.Max(-1, Math.Min(Keys.Count - 1, index));
        if (index == Selected) return;
        Selected = index;
        Invalidate();
        if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
    }

    internal void NotifyChanged()
    {
        if (Selected >= Keys.Count) Selected = Keys.Count - 1;
        Invalidate();
        if (LayoutChanged != null) LayoutChanged(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int key = KeyAt(e.Location);
        Select(key);
        if (e.Button == MouseButtons.Right && key >= 0)
        {
            if (MenuRequested != null) MenuRequested(key, e.Location);
            return;
        }
        down = e.Location;
        downKey = e.Button == MouseButtons.Left ? key : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (downKey < 0 || e.Button != MouseButtons.Left) return;
        if (Math.Abs(e.X - down.X) + Math.Abs(e.Y - down.Y) < S(6)) return;
        int key = downKey;
        downKey = -1;
        DoDragDrop("slot:" + key, DragDropEffects.Move);
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); downKey = -1; }

    protected override bool IsInputKey(System.Windows.Forms.Keys keyData)
    {
        System.Windows.Forms.Keys code = keyData & System.Windows.Forms.Keys.KeyCode;
        return code == System.Windows.Forms.Keys.Left || code == System.Windows.Forms.Keys.Right || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Keys.Count == 0) return;
        int i = Selected;
        if (e.KeyCode == System.Windows.Forms.Keys.Delete && i >= 0)
        {
            Keys.RemoveAt(i);
            NotifyChanged();
        }
        else if ((e.KeyCode == System.Windows.Forms.Keys.Left || e.KeyCode == System.Windows.Forms.Keys.Right) && e.Control && i >= 0)
        {
            int j = e.KeyCode == System.Windows.Forms.Keys.Left ? i - 1 : i + 1;
            if (j < 0 || j >= Keys.Count) return;
            TouchBarKey moved = Keys[i];
            Keys[i] = Keys[j];
            Keys[j] = moved;
            Selected = j;
            NotifyChanged();
        }
        else if (e.KeyCode == System.Windows.Forms.Keys.Left)
            Select(i <= 0 ? 0 : i - 1);
        else if (e.KeyCode == System.Windows.Forms.Keys.Right)
            Select(i + 1);
        else if (e.KeyCode == System.Windows.Forms.Keys.Apps && i >= 0 && MenuRequested != null)
            MenuRequested(i, new Point(Width / 2, Height / 2));
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    // Where a drop at this point lands: replace a key, or insert before an index.
    private void Target(Point client, bool moving, out int replace, out int insert)
    {
        replace = insert = -1;
        if (!ClientRectangle.Contains(client)) return;
        if (Keys.Count == 0) { insert = 0; return; }
        Rectangle strip = Strip();
        double position = Position(client);
        if (position < 0) { insert = 0; return; }
        if (position > 1) { insert = Keys.Count; return; }
        int key = TouchBarLayout.KeyAt(Keys, position);
        double left, right;
        TouchBarLayout.Span(Keys, key, out left, out right);
        double edge = moving ? 0.5 : 0.22;
        double relative = (position - left) / Math.Max(1e-6, right - left);
        if (relative < edge) insert = key;
        else if (relative > 1 - edge) insert = key + 1;
        else replace = key;
    }

    // Only keys dragged within the editor ("slot:N" / "item:N"), not text from other apps.
    private static bool IsOwnDrag(string data)
    {
        return data.Length > 5 && (data.StartsWith("slot:", StringComparison.Ordinal) || data.StartsWith("item:", StringComparison.Ordinal));
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        string data = e.Data.GetData(typeof(string)) as string;
        int replace = -1, insert = -1;
        if (data != null && IsOwnDrag(data))
            Target(PointToClient(new Point(e.X, e.Y)), data.StartsWith("slot:", StringComparison.Ordinal), out replace, out insert);
        e.Effect = replace < 0 && insert < 0 ? DragDropEffects.None
            : data.StartsWith("slot:", StringComparison.Ordinal) ? DragDropEffects.Move : DragDropEffects.Copy;
        if (replace != dropReplace || insert != dropInsert) { dropReplace = replace; dropInsert = insert; Invalidate(); }
    }

    protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); dropReplace = dropInsert = -1; Invalidate(); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        string data = e.Data.GetData(typeof(string)) as string;
        int replace, insert;
        Target(PointToClient(new Point(e.X, e.Y)), data != null && data.StartsWith("slot:", StringComparison.Ordinal), out replace, out insert);
        dropReplace = dropInsert = -1;
        int value;
        if (data == null || (replace < 0 && insert < 0) || !IsOwnDrag(data)
            || !Int32.TryParse(data.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) { Invalidate(); return; }
        if (data.StartsWith("slot:", StringComparison.Ordinal))
        {
            if (insert < 0 || value < 0 || value >= Keys.Count) { Invalidate(); return; }
            TouchBarKey moved = Keys[value];
            Keys.RemoveAt(value);
            if (insert > value) insert--;
            Keys.Insert(insert, moved);
            Selected = insert;
            NotifyChanged();
            return;
        }
        if (replace >= 0)
        {
            Keys[replace] = new TouchBarKey(value) { Width = Keys[replace].Width };
            Selected = replace;
        }
        else
        {
            if (Keys.Count >= TouchBarLayout.MaxKeys)
            {
                if (Message != null) Message("A layer can have up to " + TouchBarLayout.MaxKeys + " keys. Drop the item onto a key to replace it.");
                Invalidate();
                return;
            }
            Keys.Insert(insert, new TouchBarKey(value));
            Selected = insert;
        }
        NotifyChanged();
        if (ItemDropped != null) ItemDropped(Selected);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        float w = S(2.2f);
        Theme.FillRound(g, Color.FromArgb(14, 14, 14), new RectangleF(1, 1, Width - 3, Height - 3), S(12));
        Theme.DrawRound(g, Focused ? Color.FromArgb(120, 120, 120) : Color.FromArgb(78, 78, 78), w,
            new RectangleF(w / 2 + 1, w / 2 + 1, Width - w - 3, Height - w - 3), S(12));
        if (Keys.Count == 0)
        {
            TextRenderer.DrawText(g, "Empty layer. Click or drag items here.", Font, ClientRectangle, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            return;
        }
        var state = new TouchBarState { Highlight = dropReplace >= 0 ? dropReplace : dropInsert >= 0 ? -1 : Selected, InsertBefore = dropInsert };
        TouchBarRenderer.Draw(g, Strip(), Keys, state, false);
    }
}

internal sealed partial class ControlPanel
{
    // Items offered in the grid; -1 opens the function-key menu.
    private static readonly int[] AvailableItems =
    {
        TouchBarActions.Esc, TouchBarActions.Mute, TouchBarActions.VolumeDown, TouchBarActions.VolumeUp, TouchBarActions.VolumeSlider, TouchBarActions.PlayPause,
        TouchBarActions.Previous, TouchBarActions.Next, TouchBarActions.BrightnessDown, TouchBarActions.BrightnessUp, TouchBarActions.BrightnessSlider,
        TouchBarActions.KeyboardDown, TouchBarActions.KeyboardUp, TouchBarActions.KeyboardSlider, TouchBarActions.Search, TouchBarActions.App,
        TouchBarActions.TaskView, TouchBarActions.Desktop, TouchBarActions.Calculator, TouchBarActions.Screenshot, TouchBarActions.Lock, TouchBarActions.Emoji,
        TouchBarActions.Notifications, TouchBarActions.Clock, TouchBarActions.Battery, TouchBarActions.Open, TouchBarActions.Website, TouchBarActions.Shortcut, TouchBarActions.FnLayer,
        TouchBarActions.None, -1
    };

    private TouchBarLayout touchBarLayout = TouchBarLayout.Default();
    private TouchBarHost touchBarHost;
    private bool touchBarLoaded;
    private string touchBarLoadError;
    private WinEventProc foregroundProc;
    private IntPtr foregroundHook;
    private static readonly string TouchBarProfile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "TouchBar.txt");

    private void LoadTouchBarProfile()
    {
        if (touchBarLoaded || preview) return;
        touchBarLoaded = true;
        try { if (File.Exists(TouchBarProfile)) touchBarLayout = TouchBarLayout.Read(TouchBarProfile); }
        catch (Exception ex) { touchBarLoadError = "The saved Touch Bar layout could not be read. " + ex.Message; }
    }

    // Called at startup: shows the saved layout when the Touch Bar display driver is present.
    // Discovery and the handover from the service (up to 7 s) run off the UI thread.
    private async Task StartTouchBar()
    {
        LoadTouchBarProfile();
        if (preview || touchBarHost != null || touchBarStarting) return;
        MacModel mac = MacModels.Current;
        if (mac.Fans >= 0 && (!mac.TouchBar || !mac.T2)) return;   // no Touch Bar, or a T1 one we can't drive
        TouchBarLayout layout = touchBarLayout;
        int generation = touchBarGeneration;
        touchBarStarting = true;
        TouchBarHost started;
        try
        {
        started = await Task.Run(() =>
        {
            string path = null;
            try { path = TouchBarDisplay.Find(); }
            catch (Exception ex) { Trace.WriteLine("Touch Bar discovery: " + ex.Message); }
            return path == null ? null : TouchBarHost.Start(layout);
        });
        }
        catch (Exception ex) { TouchBarLog.Write("Touch Bar start: " + ex.Message); return; }
        finally { touchBarStarting = false; }
        if (started == null) return;
        // Stopped (e.g. Apple's driver restored) or already started while this was waiting: drop it.
        if (IsDisposed || touchBarHost != null || generation != touchBarGeneration) { started.Dispose(); return; }
        touchBarHost = started;
        WatchForeground();
    }

    // Starting can wait up to 10 s for the service to hand the bar over: off the UI thread.
    private async Task<string> EnsureTouchBarHost()
    {
        if (preview) return "Preview mode. Hardware access is disabled.";
        if (touchBarHost != null) return null;
        if (touchBarStarting) return "The Touch Bar is still starting. Try again in a few seconds.";
        TouchBarLayout layout = touchBarLayout;
        touchBarStarting = true;
        TouchBarHost started;
        try { started = await Task.Run(() => TouchBarHost.Start(layout)); }
        finally { touchBarStarting = false; }
        if (started == null)
            return "Another openbootcamp window, or another signed-in user's openbootcamp, is driving the Touch Bar.";
        if (IsDisposed || touchBarHost != null) { if (touchBarHost != started) started.Dispose(); return null; }
        touchBarHost = started;
        WatchForeground();
        return null;
    }

    private void WatchForeground()
    {
        if (foregroundHook == IntPtr.Zero)
        {
            foregroundProc = ForegroundChanged;
            foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, foregroundProc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND, out of context
        }
        ForegroundChanged(IntPtr.Zero, 0, GetForegroundWindow(), 0, 0, 0, 0);
    }

    private void ForegroundChanged(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (touchBarHost == null || window == IntPtr.Zero) return;
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        string name = null;
        if (pid != 0 && pid != (uint)Process.GetCurrentProcess().Id)
            try { using (Process p = Process.GetProcessById((int)pid)) name = (p.ProcessName + ".exe").ToLowerInvariant(); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        else if (pid == (uint)Process.GetCurrentProcess().Id)
            return;   // keep the previous program's layer while openbootcamp itself is in front
        touchBarHost.SetProgram(name);
    }

    private bool touchBarStarting;
    private int touchBarGeneration;

    private void StopTouchBar()
    {
        touchBarGeneration++;
        if (foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(foregroundHook);
            foregroundHook = IntPtr.Zero;
        }
        if (touchBarHost != null)
        {
            touchBarHost.Dispose();
            touchBarHost = null;
        }
    }

    private void ResumeTouchBar()
    {
        if (touchBarHost != null)
            touchBarHost.Reconnect();
    }

    private void ShowTouchBarCustomizer()
    {
        LoadTouchBarProfile();
        string loadError = touchBarLoadError;
        touchBarLoadError = null;

        using (Form dialog = Theme.NewWindow("openbootcamp — Touch Bar Customization", 760, 724))
        {
            const int M = 20, W = 720;
            TouchBarLayout edit = touchBarLayout.Clone();
            string scope = null;          // null = all programs
            bool fnLayer = false;
            List<TouchBarKey> custom = TouchBarKey.Copy(edit.Main);

            Place(dialog, new Header("", "Touch Bar Layout"), M, 16, 300, 32);
            var tabs = Place(dialog, new Segmented("System", "F-Keys", "Custom"), M + W - 330, 12, 330, 38);
            Place(dialog, new Caption("Applies to", 10.5f, Theme.Muted), M, 62, 84, 34);
            var programs = Place(dialog, Dark.Combo("All programs"), M + 86, 64, 250, 30);
            var removeProgram = Place(dialog, new FlatButton("", "Remove"), M + 346, 60, 112, 38);
            var layers = Place(dialog, new Segmented("Standard", "While Fn held"), M + W - 250, 60, 250, 38);
            var preview_ = Place(dialog, new TouchBarPreview(edit.Main), M, 108, W, 80);
            var keyInfo = Place(dialog, new Caption("", 9.5f, Theme.Muted), M, 192, W, 22);
            Place(dialog, new Header("", "Available Items"), M, 218, W, 30);

            const int Columns = 6, TileHeight = 62, Pitch = 70;
            var tiles = new Tile[AvailableItems.Length];
            for (int i = 0; i < tiles.Length; i++)
            {
                int action = AvailableItems[i];
                int x = M + (i % Columns) * (W + 10) / Columns, y = 254 + (i / Columns) * Pitch;
                string glyph = action < 0 ? "" : action == TouchBarActions.None ? ""
                    : action == TouchBarActions.Esc ? "" : action == TouchBarActions.FnLayer ? ""
                    : TouchBarActions.Glyphs[action] ?? "";
                string caption = action < 0 ? "F1 – F12…" : TouchBarActions.Captions[action];
                tiles[i] = Place(dialog, new Tile(glyph, caption) { GlyphSize = 18, Font = Theme.F("Segoe UI", 9.5f), Picture = action == TouchBarActions.App ? TouchBarRenderer.Logo : null },
                    x, y, (W + 10) / Columns - 10, TileHeight);
            }
            var partial = Place(dialog, new Check("Send only the keys that change (experimental)"), M, 608, 420, 28);
            partial.Checked = edit.PartialUpdates;
            var count = Place(dialog, new Caption("", 9.5f, Theme.Muted), M + W - 220, 608, 220, 28);
            count.TextAlign = ContentAlignment.MiddleRight;
            var status = Place(dialog, new Caption(loadError ?? (preview ? "Layout preview. Hardware access is disabled." : ""), 9.5f, Theme.Muted), M, 640, W, 22);
            status.TextAlign = ContentAlignment.MiddleCenter;
            var reset = Place(dialog, new FlatButton("", "Reset to Default"), M, 670, 190, 42);
            var import = Place(dialog, new FlatButton("", "Import"), M + 200, 670, 120, 42);
            var export = Place(dialog, new FlatButton("", "Export"), M + 330, 670, 120, 42);
            var apply = Place(dialog, new FlatButton("", "Save", true), M + W - 170, 670, 170, 42);
            import.Enabled = export.Enabled = apply.Enabled = !preview;

            Func<List<TouchBarKey>> current = () => fnLayer ? edit.Fn : scope == null ? edit.Main : edit.Apps[scope];
            bool switching = false;

            Action describe = delegate
            {
                List<TouchBarKey> keys = current();
                count.Text = keys.Count + " of " + TouchBarLayout.MaxKeys + " keys";
                int i = preview_.Selected;
                if (i < 0 || i >= keys.Count)
                {
                    keyInfo.Text = "Click a key to select it. Drag keys to reorder. Right-click a key for width, label and more.";
                    return;
                }
                TouchBarKey key = keys[i];
                string text = "Key " + (i + 1) + ": " + TouchBarActions.Names[key.Action];
                if (!String.IsNullOrEmpty(key.Argument)) text += " (" + key.Argument + ")";
                if (key.Width != 1) text += " · width " + key.Width.ToString(CultureInfo.CurrentCulture) + "×";
                keyInfo.Text = text + " · Delete removes it, Ctrl+arrows move it.";
            };
            Action selectMatchingTab = delegate
            {
                switching = true;
                List<TouchBarKey> keys = current();
                tabs.SelectedIndex = TouchBarKey.Same(keys, TouchBarKey.List(TouchBarLayout.SystemPreset)) ? 0
                    : TouchBarKey.Same(keys, TouchBarKey.List(TouchBarLayout.FunctionPreset)) ? 1 : 2;
                switching = false;
            };
            Action changed = delegate
            {
                selectMatchingTab();
                describe();
                if (touchBarHost != null) touchBarHost.Preview(current());
            };
            Action showLayer = delegate
            {
                preview_.Keys = current();
                preview_.Selected = -1;
                custom = TouchBarKey.Copy(current());
                preview_.Invalidate();
                changed();
            };
            Action<List<TouchBarKey>> replaceKeys = values =>
            {
                List<TouchBarKey> keys = current();
                keys.Clear();
                keys.AddRange(TouchBarKey.Copy(values));
                preview_.Selected = -1;
                preview_.Invalidate();
                changed();
            };
            Action fillPrograms = delegate
            {
                switching = true;
                programs.Items.Clear();
                programs.Items.Add("All programs");
                foreach (string name in edit.Apps.Keys) programs.Items.Add(name);
                programs.Items.Add("Add program…");
                programs.SelectedIndex = scope == null ? 0 : programs.Items.IndexOf(scope);
                removeProgram.Enabled = scope != null;
                layers.Enabled = scope == null;
                switching = false;
            };
            fillPrograms();

            tabs.SelectedChanged += delegate
            {
                if (switching) return;
                replaceKeys(tabs.SelectedIndex == 0 ? TouchBarKey.List(TouchBarLayout.SystemPreset)
                    : tabs.SelectedIndex == 1 ? TouchBarKey.List(TouchBarLayout.FunctionPreset) : custom);
            };
            layers.SelectedChanged += delegate
            {
                if (switching) return;
                fnLayer = layers.SelectedIndex == 1;
                showLayer();
                if (fnLayer && touchBarHost != null && !touchBarHost.FnSupported)
                    status.Text = "The installed Touch Bar driver does not report the Fn key. Add an fn key to the standard layer to reach this layer by touch.";
                else if (fnLayer)
                    status.Text = "These keys show while Fn is held, or after touching an fn key.";
            };
            programs.SelectedIndexChanged += delegate
            {
                if (switching) return;
                if (programs.SelectedIndex == programs.Items.Count - 1)
                {
                    string name = PickProgram(dialog);
                    if (name != null && !edit.Apps.ContainsKey(name))
                        edit.Apps[name] = TouchBarKey.Copy(edit.Main);
                    if (name != null) scope = name;
                }
                else
                    scope = programs.SelectedIndex <= 0 ? null : (string)programs.SelectedItem;
                if (scope != null && fnLayer)
                {
                    fnLayer = false;
                    switching = true;
                    layers.SelectedIndex = 0;
                    switching = false;
                }
                fillPrograms();
                showLayer();
                if (scope != null)
                    status.Text = "These keys replace the standard layer while " + scope + " is in front. The Fn layer is shared.";
            };
            removeProgram.Click += delegate
            {
                if (scope == null) return;
                edit.Apps.Remove(scope);
                status.Text = scope + " now uses the standard layer.";
                scope = null;
                fillPrograms();
                showLayer();
            };

            preview_.LayoutChanged += delegate
            {
                custom = TouchBarKey.Copy(current());
                changed();
            };
            preview_.SelectionChanged += delegate { describe(); };
            preview_.Message += text => { status.Text = text; };
            preview_.ItemDropped += index =>
            {
                List<TouchBarKey> keys = current();
                if (index < 0 || index >= keys.Count) return;
                TouchBarKey key = keys[index];
                if (TouchBarActions.NeedsArgument(key.Action) && !ConfigureKey(dialog, key, status))
                {
                    keys.RemoveAt(index);
                    preview_.NotifyChanged();
                    return;
                }
                status.Text = TouchBarActions.Names[key.Action] + " placed on key " + (index + 1) + ".";
                preview_.Invalidate();
                changed();
            };

            Action<int> add = action =>
            {
                List<TouchBarKey> keys = current();
                if (keys.Count >= TouchBarLayout.MaxKeys)
                {
                    status.Text = "A layer can have up to " + TouchBarLayout.MaxKeys + " keys. Drag the item onto a key to replace it.";
                    return;
                }
                var key = new TouchBarKey(action);
                if (TouchBarActions.NeedsArgument(action) && !ConfigureKey(dialog, key, status))
                    return;
                int at = preview_.Selected >= 0 ? preview_.Selected + 1 : keys.Count;
                keys.Insert(at, key);
                preview_.Selected = at;
                preview_.NotifyChanged();
                status.Text = TouchBarActions.Names[action] + " added as key " + (at + 1) + ".";
            };

            var functionMenu = new ContextMenuStrip { BackColor = Theme.Tile, ForeColor = Theme.Text, ShowImageMargin = false };
            for (int f = TouchBarActions.F1; f <= TouchBarActions.F12; f++)
            {
                int action = f;
                functionMenu.Items.Add(TouchBarActions.Names[f], null, delegate { add(action); });
            }
            dialog.Disposed += delegate { functionMenu.Dispose(); };

            for (int i = 0; i < tiles.Length; i++)
            {
                Tile tile = tiles[i];
                int action = AvailableItems[i];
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

            // Key menu: width, label, target, removal.
            var keyMenu = new ContextMenuStrip { BackColor = Theme.Tile, ForeColor = Theme.Text, ShowImageMargin = false };
            dialog.Disposed += delegate { keyMenu.Dispose(); };
            preview_.MenuRequested += (index, location) =>
            {
                List<TouchBarKey> keys = current();
                if (index < 0 || index >= keys.Count) return;
                TouchBarKey key = keys[index];
                keyMenu.Items.Clear();
                ToolStripItem wider = keyMenu.Items.Add("Wider", null, delegate { key.Width = TouchBarLayout.ClampWidth(key.Width + 0.5f); preview_.NotifyChanged(); });
                wider.Enabled = key.Width < TouchBarKey.MaxWidth;
                ToolStripItem narrower = keyMenu.Items.Add("Narrower", null, delegate { key.Width = TouchBarLayout.ClampWidth(key.Width - 0.5f); preview_.NotifyChanged(); });
                narrower.Enabled = key.Width > TouchBarKey.MinWidth;
                if (key.Width != 1)
                    keyMenu.Items.Add("Normal width", null, delegate { key.Width = 1; preview_.NotifyChanged(); });
                keyMenu.Items.Add(new ToolStripSeparator());
                if (TouchBarActions.Kind(key.Action) != TouchBarKind.Blank)
                    keyMenu.Items.Add("Rename…", null, delegate
                    {
                        string label = Prompt(dialog, "Key label", "Text shown on the key (empty for the default)", 24, key.Label ?? "");
                        if (label != null) { key.Label = label; preview_.NotifyChanged(); }
                    });
                if (!String.IsNullOrEmpty(key.Label))
                    keyMenu.Items.Add("Default label", null, delegate { key.Label = null; preview_.NotifyChanged(); });
                if (TouchBarActions.NeedsArgument(key.Action))
                    keyMenu.Items.Add(key.Action == TouchBarActions.Open ? "Change target…" : key.Action == TouchBarActions.Website ? "Change address…" : "Change shortcut…", null, delegate
                    {
                        if (ConfigureKey(dialog, key, status)) preview_.NotifyChanged();
                    });
                keyMenu.Items.Add("Remove", null, delegate { keys.Remove(key); preview_.NotifyChanged(); });
                keyMenu.Show(preview_, location);
            };

            partial.CheckedChanged += delegate { edit.PartialUpdates = partial.Checked; };
            reset.Click += delegate
            {
                replaceKeys(TouchBarKey.List(fnLayer ? TouchBarLayout.FunctionPreset : TouchBarLayout.SystemPreset));
                custom = TouchBarKey.Copy(current());
                status.Text = "Default keys restored for this layer. Save or close to keep them.";
            };
            import.Click += delegate
            {
                using (var picker = new OpenFileDialog { Filter = "Touch Bar layout|*.txt", CheckFileExists = true })
                    if (picker.ShowDialog(dialog) == DialogResult.OK)
                        try
                        {
                            TouchBarLayout imported = TouchBarLayout.Read(picker.FileName);
                            List<string> targets = imported.LaunchTargets();
                            if (targets.Count > 0 && MessageBox.Show(dialog,
                                "This layout has keys that open:\n\n" + String.Join("\n", targets.ToArray())
                                + "\n\nOnly import layouts from people you trust. Import it?",
                                "Import Touch Bar layout", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                                return;
                            edit = imported;
                            scope = null;
                            fnLayer = false;
                            switching = true;
                            layers.SelectedIndex = 0;
                            partial.Checked = edit.PartialUpdates;
                            switching = false;
                            fillPrograms();
                            showLayer();
                            status.Text = "Layout imported. Save or close to keep it.";
                        }
                        catch (Exception ex) { status.Text = ex.Message; }
            };
            export.Click += delegate
            {
                using (var picker = new SaveFileDialog { Filter = "Touch Bar layout|*.txt", FileName = "Touch Bar layout.txt" })
                    if (picker.ShowDialog(dialog) == DialogResult.OK)
                        try
                        {
                            edit.Save(picker.FileName);
                            status.Text = "Layout exported.";
                        }
                        catch (Exception ex) { status.Text = ex.Message; }
            };
            apply.Click += async delegate
            {
                try { edit.Save(TouchBarProfile); }
                catch (Exception ex)
                {
                    status.Text = "The layout could not be saved. " + ex.Message;
                    return;
                }
                touchBarLayout = edit.Clone();
                string problem = null;
                try
                {
                    string path = await Task.Run(() => TouchBarDisplay.Find());
                    if (path == null && touchBarHost == null && !preview)
                    {
                        if (MessageBox.Show(dialog, "The Touch Bar can show this layout using drivers built into Windows (no Test Mode or extra driver needed). "
                                + "This switches the Touch Bar from Apple's driver and asks for administrator permission.\n\nSet up the Touch Bar display now?",
                                "Touch Bar display", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        {
                            status.Text = "Setting up the Touch Bar display…";
                            string error = await Task.Run(() => TouchBarDriverSetup.Launch(true));
                            if (error != null) problem = "Layout saved. " + error;
                            else
                            {
                                for (int i = 0; i < 20 && path == null; i++) { await Task.Delay(500); path = await Task.Run(() => TouchBarDisplay.Find()); }
                                if (path == null) problem = "Layout saved. The Touch Bar display did not appear after setup.";
                                // Start with sign-in so the layout appears as soon as possible after login.
                                try { using (var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) run.SetValue("openbootcamp", "\"" + Application.ExecutablePath + "\" --tray"); }
                                catch (Exception ex) { TouchBarLog.Write("Start on login: " + ex.Message); }
                            }
                        }
                        else
                            problem = "Layout saved. The Touch Bar display is not set up, so the Touch Bar was not updated.";
                    }
                }
                catch (Exception ex) { problem = "Layout saved. " + ex.Message; }
                if (status.IsDisposed) return;
                if (problem == null)
                {
                    status.Text = "Connecting to the Touch Bar\u2026";
                    problem = await EnsureTouchBarHost();
                }
                if (status.IsDisposed) return;
                if (problem != null) { status.Text = problem; return; }
                touchBarHost.SetLayout(touchBarLayout);
                touchBarHost.Preview(current());
                status.Text = "Layout saved and sent to the Touch Bar.";
            };

            if (touchBarHost != null)
            {
                Action<string> report = text =>
                {
                    try
                    {
                        if (!status.IsDisposed && status.IsHandleCreated)
                            status.BeginInvoke((Action)delegate { if (!status.IsDisposed && text.StartsWith("Touch Bar", StringComparison.Ordinal)) status.Text = text; });
                    }
                    catch (InvalidOperationException) { }
                };
                touchBarHost.StatusChanged += report;
                dialog.FormClosed += delegate { if (touchBarHost != null) touchBarHost.StatusChanged -= report; };
                if (loadError == null && !preview) status.Text = touchBarHost.Status;
            }
            // Edits are already live on the bar, so closing keeps them instead of silently dropping them.
            dialog.FormClosing += delegate
            {
                if (preview || touchBarHost == null || SameLayout(edit, touchBarLayout)) return;
                try { edit.Save(TouchBarProfile); touchBarLayout = edit.Clone(); touchBarHost.SetLayout(touchBarLayout); }
                catch (Exception ex) { TouchBarLog.Write("Touch Bar autosave: " + ex.Message); }
            };
            Action iconArrived = delegate { try { preview_.BeginInvoke((Action)preview_.Invalidate); } catch (InvalidOperationException) { } };
            SiteIcons.Changed += iconArrived;
            dialog.FormClosed += delegate { SiteIcons.Changed -= iconArrived; };
            dialog.FormClosed += delegate { if (touchBarHost != null) touchBarHost.Preview(null); };
            showLayer();
            Theme.ShowScaled(dialog, this);
        }
    }

    // Asks for the program or address of an Open key, or the key combination of a Shortcut key.
    private static bool ConfigureKey(IWin32Window owner, TouchBarKey key, Caption status)
    {
        if (key.Action == TouchBarActions.Website)
        {
            string initial = key.Argument ?? "";
            while (true)
            {
                string address = Prompt(owner, "Website", "Web address, for example youtube.com", 1024, initial, 520);
                if (address == null) return false;
                string url = SiteIcons.Normalize(address);
                if (url != null)
                {
                    key.Argument = url;
                    SiteIcons.Get(url);   // start fetching its icon now
                    return true;
                }
                status.Text = "\"" + address + "\" is not a web address.";
                initial = address;
            }
        }
        if (key.Action == TouchBarActions.Open)
        {
            string target = Prompt(owner, "Open app or website", "Program, file, folder or web address to open", 1024, key.Argument ?? "", 520);
            if (target == null) return false;
            key.Argument = target;
            if (String.IsNullOrEmpty(key.Label))
                key.Label = ShortName(target);
            return true;
        }
        if (key.Action == TouchBarActions.Shortcut)
        {
            string initial = key.Argument ?? "";
            while (true)
            {
                string combo = Prompt(owner, "Keyboard shortcut", "Key combination, for example Ctrl+Shift+T or Win+Shift+S", 64, initial);
                if (combo == null) return false;
                if (TouchBarActions.ParseShortcut(combo) != null)
                {
                    key.Argument = combo;
                    if (String.IsNullOrEmpty(key.Label)) key.Label = combo;
                    return true;
                }
                status.Text = "\"" + combo + "\" is not a key combination openbootcamp understands.";
                initial = combo;
            }
        }
        return true;
    }

    private static string ShortName(string target)
    {
        Uri uri;
        if (Uri.TryCreate(target, UriKind.Absolute, out uri) && !uri.IsFile && !String.IsNullOrEmpty(uri.Host))
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host.Substring(4) : uri.Host;
        try
        {
            string name = Path.GetFileNameWithoutExtension(target.Trim('"'));
            if (!String.IsNullOrEmpty(name)) return name.Length > 24 ? name.Substring(0, 24) : name;
        }
        catch (ArgumentException) { }
        return target.Length > 24 ? target.Substring(0, 24) : target;
    }

    // Lists programs with open windows; Browse picks any .exe.
    private static string PickProgram(IWin32Window owner)
    {
        var names = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int self = Process.GetCurrentProcess().Id;
        foreach (Process process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.Id == self || process.MainWindowHandle == IntPtr.Zero || String.IsNullOrEmpty(process.MainWindowTitle))
                        continue;
                    string name = TouchBarLayout.ProgramName(process.ProcessName);
                    if (name != null && !names.ContainsKey(name))
                        names[name] = process.MainWindowTitle;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }

        using (Form form = Theme.NewWindow("Choose a program", 460, 420))
        {
            Place(form, new Caption("Programs with open windows", 10.5f), 16, 10, 428, 26);
            var list = Place(form, new ListBox
            {
                BackColor = Theme.Tile, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.F("Segoe UI", 10.5f), IntegralHeight = false
            }, 16, 40, 428, 300);
            var keys = new List<string>(names.Keys);
            foreach (string name in keys)
                list.Items.Add(name + "  —  " + names[name]);
            string chosen = null;
            var browse = Place(form, new Button { Text = "Browse…" }, 16, 356, 100, 36);
            var ok = Place(form, new Button { Text = "Choose", DialogResult = DialogResult.OK }, 252, 356, 92, 36);
            var cancel = Place(form, new Button { Text = "Cancel", DialogResult = DialogResult.Cancel }, 352, 356, 92, 36);
            foreach (Button b in new[] { browse, ok, cancel })
            {
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Theme.Tile;
                b.ForeColor = Theme.Text;
                b.FlatAppearance.BorderColor = b == ok ? Theme.Accent : Theme.Border;
            }
            ok.Enabled = false;
            list.SelectedIndexChanged += delegate { ok.Enabled = list.SelectedIndex >= 0; };
            list.DoubleClick += delegate { if (list.SelectedIndex >= 0) { form.DialogResult = DialogResult.OK; } };
            browse.Click += delegate
            {
                using (var picker = new OpenFileDialog { Filter = "Programs|*.exe", CheckFileExists = true })
                    if (picker.ShowDialog(form) == DialogResult.OK)
                    {
                        chosen = TouchBarLayout.ProgramName(Path.GetFileName(picker.FileName));
                        form.DialogResult = DialogResult.OK;
                    }
            };
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            if (Theme.ShowScaled(form, owner) != DialogResult.OK) return null;
            if (chosen != null) return chosen;
            return list.SelectedIndex >= 0 ? keys[list.SelectedIndex] : null;
        }
    }

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}

internal sealed partial class ControlPanel
{
    private static bool SameLayout(TouchBarLayout a, TouchBarLayout b)
    {
        if (a.PartialUpdates != b.PartialUpdates || !TouchBarKey.Same(a.Main, b.Main) || !TouchBarKey.Same(a.Fn, b.Fn) || a.Apps.Count != b.Apps.Count)
            return false;
        foreach (var app in a.Apps)
        {
            List<TouchBarKey> other;
            if (!b.Apps.TryGetValue(app.Key, out other) || !TouchBarKey.Same(app.Value, other)) return false;
        }
        return true;
    }
}
