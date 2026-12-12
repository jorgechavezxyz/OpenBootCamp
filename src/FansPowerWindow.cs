using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

// Fan curve chart: percent of the fan's range against CPU temperature. Drag a point to change it;
// neighbours move with it so the curve always rises or stays level.
internal sealed class FanCurveChart : UiControl
{
    private static readonly int[] Temperatures = CoolingHardware.CurveTemperatures;
    internal int[] Curve;
    internal Color LineColor;
    internal event EventHandler CurveChanged;
    private int drag = -1;

    internal FanCurveChart(string title, int[] curve, Color color)
    {
        Text = title;
        Curve = curve;
        LineColor = color;
        Font = Theme.F("Segoe UI", 10f);
        Cursor = Cursors.Default;
        AccessibleName = title;
    }

    private Rectangle Plot() { return new Rectangle((int)S(50), (int)S(38), Math.Max(1, Width - (int)S(68)), Math.Max(1, Height - (int)S(72))); }

    private int PointX(Rectangle plot, int i)
    {
        return plot.Left + (Temperatures[i] - Temperatures[0]) * plot.Width / (Temperatures[Temperatures.Length - 1] - Temperatures[0]);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Rectangle plot = Plot();
        if (e.Button != MouseButtons.Left || !Rectangle.Inflate(plot, (int)S(12), (int)S(12)).Contains(e.Location)) return;
        drag = 0;
        for (int i = 1; i < Curve.Length; i++)
            if (Math.Abs(e.X - PointX(plot, i)) < Math.Abs(e.X - PointX(plot, drag))) drag = i;
        Capture = true;
        SetAt(e.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Rectangle plot = Plot();
        if (drag >= 0) { SetAt(e.Y); return; }
        bool near = false;
        for (int i = 0; i < Curve.Length; i++)
        {
            int y = plot.Bottom - Curve[i] * plot.Height / 100;
            if (Math.Abs(e.X - PointX(plot, i)) < S(10) && Math.Abs(e.Y - y) < S(10)) near = true;
        }
        Cursor = near ? Cursors.SizeNS : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = -1; Capture = false; }

    private void SetAt(int y)
    {
        Rectangle plot = Plot();
        int value = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (plot.Bottom - y) / plot.Height)));
        Curve[drag] = value;
        for (int i = drag + 1; i < Curve.Length; i++) Curve[i] = Math.Max(Curve[i], value);
        for (int i = drag - 1; i >= 0; i--) Curve[i] = Math.Min(Curve[i], value);
        Invalidate();
        if (CurveChanged != null) CurveChanged(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = Prepare(e);
        Theme.FillRound(g, Theme.Card, new RectangleF(0, 0, Width - 1, Height - 1), S(8));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, (int)S(8), Width, (int)S(22)), Theme.Text, TextFormatFlags.HorizontalCenter);
        Rectangle plot = Plot();
        using (var small = new Font("Segoe UI", 9f * Theme.Density))
        using (var grid = new Pen(Color.FromArgb(62, 62, 62)))
        {
            for (int v = 0; v <= 100; v += 25)
            {
                int y = plot.Bottom - v * plot.Height / 100;
                g.DrawLine(grid, plot.Left, y, plot.Right, y);
                TextRenderer.DrawText(g, v == 0 ? "OFF" : v + "%", small, new Rectangle(0, y - (int)S(9), plot.Left - (int)S(6), (int)S(18)), Theme.Muted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            for (int i = 0; i < Temperatures.Length; i++)
            {
                int x = PointX(plot, i);
                g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
                TextRenderer.DrawText(g, Units.Axis(Temperatures[i]), small, new Rectangle(x - (int)S(20), plot.Bottom + (int)S(6), (int)S(40), (int)S(18)), Theme.Muted,
                    TextFormatFlags.HorizontalCenter);
            }
        }
        var points = new Point[Curve.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = new Point(PointX(plot, i), plot.Bottom - Curve[i] * plot.Height / 100);
        using (var line = new Pen(LineColor, S(2.2f)))
            g.DrawLines(line, points);
        using (var fill = new SolidBrush(LineColor))
            foreach (Point p in points)
                g.FillEllipse(fill, p.X - S(6), p.Y - S(6), S(12), S(12));
    }
}

internal sealed partial class ControlPanel
{
    private static readonly string CpuProfilesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "CpuProfiles.xml");

    private static void ShowEnergyPreference(Form owner)
    {
        ProcessorPower preference;
        try { preference = ProcessorPower.ReadEnergyPreference(); }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "Speed Shift EPP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using (Form dialog = Theme.NewWindow("Speed Shift EPP", 390, 282))
        {
            Place(dialog, new Caption("Active Windows power plan. 0 favors speed, 100 favors efficiency.", 9.5f, Theme.Muted), 18, 12, 354, 28);
            Place(dialog, new Caption("Plugged in", 10.5f), 18, 52, 240, 24);
            var acValue = Place(dialog, new Caption("", 10.5f), 310, 52, 62, 24);
            var ac = Place(dialog, new Slider { Minimum = 0, Maximum = 100, Value = (int)preference.Ac, AccessibleName = "Plugged-in energy preference" }, 18, 78, 354, 28);
            Place(dialog, new Caption("On battery", 10.5f), 18, 116, 240, 24);
            var dcValue = Place(dialog, new Caption("", 10.5f), 310, 116, 62, 24);
            var dc = Place(dialog, new Slider { Minimum = 0, Maximum = 100, Value = (int)preference.Dc, AccessibleName = "Battery energy preference" }, 18, 142, 354, 28);
            acValue.Text = ac.Value + " %";
            dcValue.Text = dc.Value + " %";
            ac.ValueChanged += delegate { acValue.Text = ac.Value + " %"; };
            dc.ValueChanged += delegate { dcValue.Text = dc.Value + " %"; };

            var apply = Place(dialog, new FlatButton("", "Apply", true), 18, 194, 100, 36);
            apply.Click += delegate
            {
                try
                {
                    preference.Change((uint)ac.Value, (uint)dc.Value);
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(dialog, ex.Message, "Speed Shift EPP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            Theme.ShowScaled(dialog, owner);
        }
    }

    // Runs openbootcamp elevated with the given arguments and waits. False if UAC was declined or it failed.
    private static bool RunAddonHelper(string arguments)
    {
        try
        {
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--throttlestop " + arguments) { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit(120000);
                return p.HasExited && p.ExitCode == 0;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static void ShowThrottleStopAddon(Form owner)
    {
        using (Form dialog = Theme.NewWindow("ThrottleStop add-on", 430, 330))
        {
            Place(dialog, new Caption("Lets openbootcamp turn off BD PROCHOT, the signal your Mac's power controller uses to slow the CPU, "
                + "through ThrottleStop " + ThrottleStopAddon.Version + ". Everything else in ThrottleStop stays off, so it never touches "
                + "openbootcamp's power limits, Speed Shift or turbo settings.", 9.5f, Theme.Muted), 18, 12, 394, 84);
            var state = Place(dialog, new Caption("", 10.5f), 18, 100, 394, 44);
            var bd = Place(dialog, new Check("Turn off BD PROCHOT"), 18, 148, 394, 26);
            Place(dialog, new Caption("Only if your Mac throttles with a healthy charger and battery. With it off, a worn battery or weak charger "
                + "can cause sudden shutdowns under load. Untick it and choose Apply to turn it back on.", 9f, Theme.Muted), 44, 176, 368, 56);
            var setup = Place(dialog, new FlatButton("", "Set up…", true), 18, 244, 120, 36);
            var apply = Place(dialog, new FlatButton("", "Apply", true), 18, 244, 120, 36);
            var remove = Place(dialog, new FlatButton("", "Remove"), 146, 244, 120, 36);
            var help = Place(dialog, new FlatButton("", "Instructions"), 292, 244, 120, 36);
            help.Click += delegate { try { System.Diagnostics.Process.Start(ThrottleStopAddon.DocsUrl); } catch (Exception) { } };

            Action refresh = delegate
            {
                bool other, installed = ThrottleStopAddon.Installed;
                bool running = ThrottleStopAddon.Running(out other);
                setup.Visible = !installed;
                apply.Visible = remove.Visible = bd.Enabled = installed;
                bd.Checked = installed && ThrottleStopAddon.BdProchotOff;
                state.Text = !installed ? "Not set up. Download ThrottleStop " + ThrottleStopAddon.Version + " (see Instructions), then choose Set up."
                    : other ? "Another copy of ThrottleStop is running. Close it: two copies fight over the same settings."
                    : running ? "Active: ThrottleStop " + ThrottleStopAddon.Version + " is running in the background."
                    : "Set up, but ThrottleStop isn't running. Choose Apply to start it. If it still doesn't run, Windows may be blocking its driver (Memory integrity).";
            };

            setup.Click += delegate
            {
                string file = ThrottleStopAddon.Find();
                if (file != null)
                {
                    DialogResult use = MessageBox.Show(dialog, "Found ThrottleStop " + ThrottleStopAddon.Version + ":\n" + file + "\n\nUse this file? Choose No to pick another one.",
                        "ThrottleStop add-on", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (use == DialogResult.Cancel) return;
                    if (use == DialogResult.No) file = null;
                }
                if (file == null)
                    using (var pick = new OpenFileDialog { Title = "Choose ThrottleStop " + ThrottleStopAddon.Version, Filter = "ThrottleStop zip or ThrottleStop.exe (*.zip;*.exe)|*.zip;*.exe" })
                    {
                        if (pick.ShowDialog(dialog) != DialogResult.OK) return;
                        file = pick.FileName;
                    }
                if (ThrottleStopAddon.Identify(file) == null)
                {
                    MessageBox.Show(dialog, "That file isn't ThrottleStop " + ThrottleStopAddon.Version + " from TechPowerUp. Download exactly that version (see Instructions).",
                        "ThrottleStop add-on", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!RunAddonHelper("install \"" + file + "\"")) { refresh(); return; }
                if (MessageBox.Show(dialog, "ThrottleStop is set up in openbootcamp's folder. Move the downloaded copy (" + Path.GetFileName(file) + ") to the Recycle Bin?",
                    "ThrottleStop add-on", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
                    catch (Exception) { }
                }
                refresh();
            };
            apply.Click += delegate { RunAddonHelper("apply " + (bd.Checked ? "1" : "0")); refresh(); };
            remove.Click += delegate { RunAddonHelper("remove"); refresh(); };
            refresh();
            Theme.ShowScaled(dialog, owner);
        }
    }

    private void ShowFansAndPower()
    {
        using (Form dialog = Theme.NewWindow("Fans and Power — " + FriendlyModel(model), 760, 620))
        {
            const int L = 18, LW = 260, R = 300, RW = 442;
            int y = 16;

            // ── Power behavior ──
            Place(dialog, new Header("", "Power Behavior"), L, y, LW, 30);
            y += 38;
            var behavior = Place(dialog, Dark.Combo("Silent", "Balanced (Recommended)", "Performance", "Turbo", "Custom"), L, y, LW, 32);
            y += 50;
            Place(dialog, new Header("", "CPU Max State"), L, y, LW, 30);
            y += 36;
            Place(dialog, new Caption("Plugged in", 10.5f), L, y, LW - 90, 24);
            var acValue = Place(dialog, new Caption("", 10.5f, null, true), L + LW - 90, y, 90, 24);
            acValue.TextAlign = ContentAlignment.MiddleRight;
            y += 24;
            var ac = Place(dialog, new Slider { Minimum = 5, Maximum = 100, AccessibleName = "Plugged-in processor limit" }, L - 4, y, LW + 8, 28);
            y += 38;
            Place(dialog, new Caption("On battery", 10.5f), L, y, LW - 90, 24);
            var dcValue = Place(dialog, new Caption("", 10.5f, null, true), L + LW - 90, y, 90, 24);
            dcValue.TextAlign = ContentAlignment.MiddleRight;
            y += 24;
            var dc = Place(dialog, new Slider { Minimum = 5, Maximum = 100, AccessibleName = "Battery processor limit" }, L - 4, y, LW + 8, 28);
            y += 34;
            Place(dialog, new Caption("Below 100 % turns Turbo Boost off.", 9.5f, Theme.Muted), L, y, LW, 22);
            y += 36;

            Place(dialog, new Header("", "Saved Profiles"), L, y, LW, 30);
            y += 38;
            var profiles = Place(dialog, Dark.Combo(), L, y, LW, 32);
            y += 44;
            var saveProfile = Place(dialog, new FlatButton("", "Save as…"), L, y, (LW - 8) / 2, 36);
            var deleteProfile = Place(dialog, new FlatButton("", "Delete"), L + (LW + 8) / 2, y, (LW - 8) / 2, 36);
            y += 50;
            var applyPower = Place(dialog, new FlatButton("", "Apply Power Limits", true), L, y, LW, 42);

            var energyPreference = Place(dialog, new FlatButton("", "Speed Shift EPP…"), L, y + 52, LW, 36);
            energyPreference.Enabled = !preview;
            energyPreference.Click += delegate { ShowEnergyPreference(dialog); };
            var throttleStop = Place(dialog, new FlatButton("", "ThrottleStop add-on…"), L, y + 96, LW, 36);
            throttleStop.Enabled = !preview;
            throttleStop.Click += delegate { ShowThrottleStopAddon(dialog); };

            // ── Fan curves ──
            Place(dialog, new Header("", "Fan Curves"), R, 16, RW, 30);
            var draft = new[] { (int[])fanCurves[0].Clone(), (int[])fanCurves[1].Clone() };
            var fan1 = Place(dialog, new FanCurveChart("Fan 1 Profile, % / " + Units.Suffix, draft[0], Theme.Accent), R, 54, RW, 236);
            var fan2 = Place(dialog, new FanCurveChart("Fan 2 Profile, % / " + Units.Suffix, draft[1], Theme.Red), R, 300, RW, 236);
            var link = Place(dialog, new Check("Same curve for both fans"), R, 538, RW, 26);
            int fanCount = CoolingHardware.KnownFans > 0 ? CoolingHardware.KnownFans : MacModels.Current.Fans;
            if (fanCount == 1)
            {
                // One fan: one curve, full height. The second curve mirrors it (the worker takes two).
                fan1.Text = fan1.AccessibleName = "Fan Profile, % / " + Units.Suffix;
                fan1.Height = 538 - 54 - 10;
                fan2.Visible = link.Visible = false;
                link.Checked = true;
            }
            else if (fanCount > 2)
            {
                // Fans 3 and up follow the second curve: say so, and start with one curve for all.
                link.Text = "Same curve for all fans";
                fan2.Text = fan2.AccessibleName = "Fans 2–" + fanCount + " Profile, % / " + Units.Suffix;
                link.Checked = true;
            }

            var defaults = Place(dialog, new FlatButton("", "Factory Defaults"), L, 566, LW, 40);
            var status = Place(dialog, new Caption("", 9.5f, Theme.Muted), R, 570, RW - 250, 36);
            var applyCurves = Place(dialog, new FlatButton("", "Apply Custom Fan Curve", true), R + RW - 240, 566, 240, 40);

            // ── Behaviour ──
            bool syncing = false;
            Action matchBehavior = delegate
            {
                int match = 4;
                for (int i = 0; i < ModeLimits.Length; i++)
                    if (ac.Value == ModeLimits[i][0] && dc.Value == ModeLimits[i][1]) match = i;
                syncing = true;
                behavior.SelectedIndex = match;
                syncing = false;
            };
            ac.ValueChanged += delegate { acValue.Text = ac.Value + " %"; matchBehavior(); };
            dc.ValueChanged += delegate { dcValue.Text = dc.Value + " %"; matchBehavior(); };
            behavior.SelectedIndexChanged += delegate
            {
                if (syncing || behavior.SelectedIndex >= 4) return;
                ac.Value = (int)ModeLimits[behavior.SelectedIndex][0];
                dc.Value = (int)ModeLimits[behavior.SelectedIndex][1];
            };
            ac.Value = power != null ? (int)Math.Max(5, power.Ac) : 100;
            dc.Value = power != null ? (int)Math.Max(5, power.Dc) : 100;
            acValue.Text = ac.Value + " %";
            dcValue.Text = dc.Value + " %";
            matchBehavior();
            ac.Enabled = dc.Enabled = behavior.Enabled = applyPower.Enabled = power != null || preview;

            var store = new CpuProfileStore(CpuProfilesPath);
            Action<List<CpuProfile>> populate = values =>
            {
                profiles.Items.Clear();
                profiles.Items.AddRange(values.ToArray());
                deleteProfile.Enabled = false;
            };
            try { populate(store.Load()); }
            catch (Exception ex) { status.Text = ex.Message; }
            profiles.SelectedIndexChanged += delegate
            {
                var selected = profiles.SelectedItem as CpuProfile;
                deleteProfile.Enabled = selected != null;
                if (selected == null) return;
                ac.Value = (int)Math.Max(5, selected.PluggedIn);
                dc.Value = (int)Math.Max(5, selected.Battery);
                status.Text = "Profile loaded. Apply Power Limits to use it.";
            };
            saveProfile.Click += delegate
            {
                string name = Prompt(dialog, "Save CPU profile", "Profile name");
                if (name == null) return;
                try
                {
                    populate(store.Update(name, (uint)ac.Value, (uint)dc.Value, false));
                    status.Text = "Profile saved.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            deleteProfile.Click += delegate
            {
                var selected = profiles.SelectedItem as CpuProfile;
                if (selected == null || MessageBox.Show(dialog, "Delete “" + selected.Name + "”?", "Delete CPU profile",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                try
                {
                    populate(store.Update(selected.Name, 0, 0, true));
                    status.Text = "Profile deleted.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            applyPower.Click += delegate
            {
                if (preview) { status.Text = "Preview mode. Limits were not applied."; return; }
                string error;
                status.Text = ApplyProcessorLimits((uint)ac.Value, (uint)dc.Value, out error)
                    ? "Windows confirmed both CPU limits." : error;
            };

            bool linking = false;
            link.CheckedChanged += delegate
            {
                if (!link.Checked) return;
                Array.Copy(draft[0], draft[1], draft[0].Length);
                fan2.Invalidate();
            };
            fan1.CurveChanged += delegate
            {
                if (!link.Checked || linking) return;
                Array.Copy(draft[0], draft[1], draft[0].Length);
                fan2.Invalidate();
            };
            fan2.CurveChanged += delegate
            {
                if (!link.Checked) return;
                linking = true;
                Array.Copy(draft[1], draft[0], draft[1].Length);
                fan1.Invalidate();
                linking = false;
            };
            defaults.Click += delegate
            {
                Array.Copy(DefaultCurve(), draft[0], draft[0].Length);
                Array.Copy(DefaultCurve(), draft[1], draft[1].Length);
                fan1.Invalidate();
                fan2.Invalidate();
                status.Text = "Default curves restored. Apply to use them.";
            };
            applyCurves.Click += async delegate
            {
                try { CoolingHardware.ValidateCurves(draft); }
                catch (ArgumentException ex) { status.Text = ex.Message; return; }
                Array.Copy(draft[0], fanCurves[0], draft[0].Length);
                Array.Copy(draft[1], fanCurves[1], draft[1].Length);
                if (!preview) SaveFanCurves();
                if (preview || !coolingReady)
                {
                    status.Text = preview ? "Curves kept for this preview." : "Curves saved. Set up cooling in the main window to run them.";
                    return;
                }
                status.Text = "Curves saved and applied.";
                await ApplyCurvesNow();
            };
            Theme.ShowScaled(dialog, this);
        }
    }

    private async Task ApplyCurvesNow()
    {
        if (fanControlStop != null)
        {
            pendingFanMode = 2;
            fanControlStop.Cancel();
            return;
        }
        await SelectFanMode(2);
    }

    private static string Prompt(IWin32Window owner, string title, string label, int maxLength = 40, string initial = null, int width = 360)
    {
        using (Form form = Theme.NewWindow(title, width, 150))
        {
            Place(form, new Caption(label, 10.5f), 16, 12, width - 32, 26);
            var box = Place(form, new TextBox
            {
                MaxLength = maxLength, BackColor = Theme.Tile, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.F("Segoe UI", 11f), Text = initial ?? ""
            }, 16, 42, width - 32, 30);
            var ok = Place(form, new Button { Text = "Save", DialogResult = DialogResult.OK }, 168, 96, 84, 36);
            var cancel = Place(form, new Button { Text = "Cancel", DialogResult = DialogResult.Cancel }, 260, 96, 84, 36);
            foreach (Button b in new[] { ok, cancel })
            {
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Theme.Tile;
                b.FlatAppearance.BorderColor = b == ok ? Theme.Accent : Theme.Border;
            }
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            return Theme.ShowScaled(form, owner) == DialogResult.OK && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
        }
    }
}
