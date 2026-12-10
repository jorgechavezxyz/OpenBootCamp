using System;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ControlPanel
{
    private const int TouchBarSlots = 6;
    private const int TouchBarLabelLimit = 18;
    private readonly string[] touchBarLabels = { "Esc", "Volume down", "Mute", "Volume up", "Play / pause", "F1" };
    private readonly int[] touchBarActions = { 1, 3, 2, 4, 5, 8 };
    private TouchBarInput activeTouchBarInput;
    private bool touchBarLoaded;
    private bool touchBarTransferInProgress;
    private static readonly string TouchBarProfile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "TouchBar.txt");

    private void BuildTouchBar(TableLayoutPanel page)
    {
        var status = LabelFor(preview ? "Layout preview. Hardware access is disabled."
            : "Check driver to see whether custom display output is available.", 10, Muted);
        if (!touchBarLoaded && !preview)
        {
            touchBarLoaded = true;
            try
            {
                if (File.Exists(TouchBarProfile)) LoadTouchBarLayout(TouchBarProfile);
            }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
            catch (IOException ex) { status.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
        }

        var strip = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black, AccessibleName = "Touch Bar layout preview" };
        strip.Paint += delegate(object sender, PaintEventArgs e) { DrawTouchBar(e.Graphics, strip.ClientRectangle, touchBarLabels); };
        strip.Resize += delegate { strip.Invalidate(); };
        AddRow(page, strip, 42);
        AddRow(page, LabelFor("Drag tiles to reorder. Edit labels and actions below.", 10, Muted), 29);
        var labelFields = new TextBox[TouchBarSlots];
        var actionFields = new ComboBox[TouchBarSlots];

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4, Margin = Padding.Empty };
        for (int column = 0; column < 3; column++)
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        for (int i = 0; i < TouchBarSlots; i++)
        {
            int slot = i;
            var field = new TextBox
            {
                Text = touchBarLabels[i], MaxLength = TouchBarLabelLimit, Dock = DockStyle.Fill,
                BackColor = Surface, ForeColor = Color.WhiteSmoke, AccessibleName = "Button " + (i + 1) + " label"
            };
            field.TextChanged += delegate
            {
                touchBarLabels[slot] = field.Text;
                strip.Invalidate();
            };
            int row = 2 * (i / 3);
            fields.Controls.Add(field, i % 3, row);
            var binding = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
                AccessibleName = "Button " + (i + 1) + " action"
            };
            binding.Items.AddRange(TouchBarActions.Names);
            binding.SelectedIndex = touchBarActions[slot];
            binding.SelectedIndexChanged += delegate { touchBarActions[slot] = binding.SelectedIndex; };
            fields.Controls.Add(binding, i % 3, row + 1);
            labelFields[i] = field;
            actionFields[i] = binding;
        }
        AddRow(page, fields, 120);

        Action refreshFields = delegate
        {
            for (int i = 0; i < TouchBarSlots; i++)
            {
                labelFields[i].Text = touchBarLabels[i];
                actionFields[i].SelectedIndex = touchBarActions[i];
            }
            strip.Invalidate();
        };
        int dragged = -1;
        strip.MouseDown += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                dragged = TouchBarActions.TileAt((double)e.X / strip.Width, TouchBarSlots);
        };
        strip.MouseUp += delegate(object sender, MouseEventArgs e)
        {
            int from = dragged;
            dragged = -1;
            if (e.Button != MouseButtons.Left || !strip.ClientRectangle.Contains(e.Location))
                return;
            int to = TouchBarActions.TileAt((double)e.X / strip.Width, TouchBarSlots);
            if (from < 0 || to < 0)
                return;
            if (from != to)
            {
                MoveTile(touchBarLabels, from, to);
                MoveTile(touchBarActions, from, to);
                refreshFields();
                status.Text = "Tile moved to position " + (to + 1) + ".";
            }
            else if (!String.IsNullOrWhiteSpace(touchBarLabels[to]))
                status.Text = touchBarLabels[to] + " → " + TouchBarActions.Names[touchBarActions[to]];
        };

        var profileActions = ButtonRow();
        var save = Action("Save layout", true);
        var detect = Action("Check driver");
        var displayActions = ButtonRow();
        var show = Action("Show on Touch Bar");
        var clear = Action("Clear display");
        var brightnessActions = ButtonRow();
        var brighten = Action("Full brightness");
        var dim = Action("Dim Touch Bar");
        brightnessActions.Controls.Add(brighten);
        brightnessActions.Controls.Add(dim);
        profileActions.Controls.Add(save);
        var load = Action("Import layout");
        var export = Action("Export layout");
        profileActions.Controls.Add(load);
        profileActions.Controls.Add(export);
        displayActions.Controls.Add(detect);
        displayActions.Controls.Add(show);
        displayActions.Controls.Add(clear);
        foreach (Button button in new[] { save, load, export, detect, show, clear, brighten, dim })
        {
            button.Padding = new Padding(2, 0, 2, 0);
            button.Margin = new Padding(0, 0, 5, 4);
        }
        AddRow(page, profileActions, 43);
        AddRow(page, displayActions, 43);
        AddRow(page, brightnessActions, 43);
        AddRow(page, status, 45);
        save.Enabled = load.Enabled = export.Enabled = detect.Enabled = !preview;
        brighten.Enabled = dim.Enabled = !preview;
        string path = null;
        show.Enabled = clear.Enabled = false;

        save.Click += delegate
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TouchBarProfile));
                SaveTouchBarLayout(TouchBarProfile);
                status.Text = "Layout saved.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        load.Click += delegate
        {
            using (var picker = new OpenFileDialog { Filter = "Touch Bar layout|*.txt", CheckFileExists = true })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    try
                    {
                        LoadTouchBarLayout(picker.FileName);
                        refreshFields();
                        status.Text = "Layout imported. Select Save layout to keep it as your default.";
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
        };
        export.Click += delegate
        {
            using (var picker = new SaveFileDialog { Filter = "Touch Bar layout|*.txt", FileName = "Touch Bar layout.txt" })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    try
                    {
                        SaveTouchBarLayout(picker.FileName);
                        status.Text = "Layout exported.";
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
        };
        Action checkDriver = delegate
        {
            path = null;
            try
            {
                path = TouchBarDisplay.Find();
                status.Text = path == null ? "Custom display driver unavailable. You can still edit layouts and adjust brightness."
                    : "DFR display interface found. Custom output is ready to test.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
            show.Enabled = clear.Enabled = path != null;
        };
        detect.Click += delegate { checkDriver(); };
        Func<bool, Task> transfer = async erase =>
        {
            touchBarTransferInProgress = true;
            StopTouchBarInput();
            detect.Enabled = show.Enabled = clear.Enabled = false;
            var labels = (string[])touchBarLabels.Clone();
            var actions = (int[])touchBarActions.Clone();
            string target = path;
            try
            {
                await Task.Run(delegate
                {
                    byte[] frame = null;
                    if (!erase)
                        using (var bitmap = new Bitmap(TouchBarDisplay.Width, TouchBarDisplay.Height))
                        {
                            using (Graphics graphics = Graphics.FromImage(bitmap))
                                DrawTouchBar(graphics, new Rectangle(0, 0, bitmap.Width, bitmap.Height), labels);
                            frame = TouchBarDisplay.Encode(bitmap);
                        }
                    TouchBarDisplay.Send(target, frame);
                });
                if (!status.IsDisposed)
                    status.Text = erase ? "Display cleared." : StartTouchBarInput(labels, actions);
            }
            catch (Exception ex)
            {
                path = null;
                if (!status.IsDisposed)
                    status.Text = ex.Message + " Check the driver again.";
            }
            finally
            {
                touchBarTransferInProgress = false;
                if (!status.IsDisposed)
                {
                    detect.Enabled = true;
                    show.Enabled = clear.Enabled = path != null;
                }
            }
        };
        show.Click += async delegate { await transfer(false); };
        clear.Click += async delegate { await transfer(true); };

        Func<TouchBarBacklightMode, Task> setBrightness = async mode =>
        {
            brighten.Enabled = dim.Enabled = false;
            try
            {
                await Task.Run(delegate
                {
                    using (var backlight = TouchBarBacklight.Open())
                        backlight.SetMode(mode);
                });
                if (!status.IsDisposed)
                    status.Text = mode == TouchBarBacklightMode.Full ? "Full brightness applied." : "Dim brightness applied.";
            }
            catch (Exception ex)
            {
                if (!status.IsDisposed)
                    status.Text = ex.Message;
            }
            finally
            {
                if (!status.IsDisposed)
                    brighten.Enabled = dim.Enabled = true;
            }
        };
        brighten.Click += async delegate { await setBrightness(TouchBarBacklightMode.Full); };
        dim.Click += async delegate { await setBrightness(TouchBarBacklightMode.Dim); };
        if (!preview)
            checkDriver();
    }

    private static void MoveTile<T>(T[] values, int from, int to)
    {
        T moved = values[from];
        if (from < to)
            Array.Copy(values, from + 1, values, from, to - from);
        else
            Array.Copy(values, to, values, to + 1, from - to);
        values[to] = moved;
    }

    private void LoadTouchBarLayout(string path)
    {
        if (new FileInfo(path).Length > 4096)
            throw new InvalidDataException("The Touch Bar layout file is too large.");
        string[] lines = File.ReadAllLines(path);
        if (lines.Length != TouchBarSlots && lines.Length != TouchBarSlots * 2)
            throw new InvalidDataException("Expected six labels with optional action bindings.");

        var actions = new int[TouchBarSlots];
        for (int i = 0; i < TouchBarSlots; i++)
        {
            if (lines.Length == TouchBarSlots)
                actions[i] = Math.Max(0, Array.FindIndex(TouchBarActions.Names,
                    name => String.Equals(name, lines[i], StringComparison.OrdinalIgnoreCase)));
            else if (!Int32.TryParse(lines[TouchBarSlots + i], NumberStyles.None, CultureInfo.InvariantCulture, out actions[i])
                || actions[i] < 0 || actions[i] >= TouchBarActions.Names.Length)
                throw new InvalidDataException("The layout contains an unknown action.");
        }

        for (int i = 0; i < TouchBarSlots; i++)
        {
            touchBarLabels[i] = lines[i].Substring(0, Math.Min(lines[i].Length, TouchBarLabelLimit));
            touchBarActions[i] = actions[i];
        }
    }

    private void SaveTouchBarLayout(string path)
    {
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var lines = new string[TouchBarSlots * 2];
            for (int i = 0; i < TouchBarSlots; i++)
                lines[i] = touchBarLabels[i].Replace("\r", "").Replace("\n", "");
            for (int i = 0; i < TouchBarSlots; i++)
                lines[i + TouchBarSlots] = touchBarActions[i].ToString(CultureInfo.InvariantCulture);
            File.WriteAllLines(staging, lines);
            if (File.Exists(path))
                File.Replace(staging, path, null);
            else
                File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    private string StartTouchBarInput(string[] labels, int[] actions)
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

                        int slot = TouchBarActions.TileAt(position, labels.Length);
                        if (slot >= 0 && !String.IsNullOrWhiteSpace(labels[slot]))
                            TouchBarActions.Press(actions[slot]);
                    });
                }
                catch (InvalidOperationException) { }
            });
            activeTouchBarInput = opened;
            return "Layout sent. Touch input enabled.";
        }
        catch (Exception ex)
        {
            return "Layout sent. " + ex.Message;
        }
    }

    private void StopTouchBarInput()
    {
        var input = activeTouchBarInput;
        activeTouchBarInput = null;
        if (input != null)
            input.Dispose();
    }

    private static void DrawTouchBar(Graphics graphics, Rectangle bounds, string[] labels)
    {
        if (bounds.Width < TouchBarSlots * 6 || bounds.Height < 10)
            return;

        graphics.Clear(Color.Black);
        using (var tile = new SolidBrush(Color.FromArgb(48, 43, 40)))
        using (var font = new Font("Segoe UI", bounds.Width > 1000 ? 25 : 8, FontStyle.Bold))
        {
            for (int i = 0; i < labels.Length; i++)
            {
                if (String.IsNullOrWhiteSpace(labels[i]))
                    continue;

                int left = bounds.Left + i * bounds.Width / labels.Length;
                int right = bounds.Left + (i + 1) * bounds.Width / labels.Length;
                var key = new Rectangle(left + 3, bounds.Top + 4, right - left - 6, bounds.Height - 8);
                graphics.FillRectangle(tile, key);
                TextRenderer.DrawText(graphics, labels[i], font, key, Color.WhiteSmoke,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
