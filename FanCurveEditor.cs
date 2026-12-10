using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class FanCurveEditor : Form
{
    private static readonly int[] Temperatures = CoolingHardware.CurveTemperatures;
    private readonly int[][] curves;
    private readonly NumericUpDown[] speeds = new NumericUpDown[Temperatures.Length];
    private readonly ComboBox fan = new ComboBox();
    private readonly Panel chart;
    private readonly Color accent;
    private readonly Color muted;
    private bool loading;
    private int dragPoint = -1;

    internal FanCurveEditor(int[][] sessionCurves, Color background, Color surface, Color accent, Color muted)
    {
        curves = new[] { (int[])sessionCurves[0].Clone(), (int[])sessionCurves[1].Clone() };
        this.accent = accent;
        this.muted = muted;
        Text = "Fan curves";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 405);
        MinimumSize = new Size(536, 444);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = background;
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        Controls.Add(layout);

        fan.Items.AddRange(new object[] { "Fan 1", "Fan 2" });
        fan.DropDownStyle = ComboBoxStyle.DropDownList;
        fan.AccessibleName = "Fan";
        layout.Controls.Add(fan, 0, 0);

        chart = new Panel { Dock = DockStyle.Fill, BackColor = surface, AccessibleName = "Fan curve chart" };
        chart.Paint += DrawChart;
        chart.Resize += delegate { chart.Invalidate(); };
        chart.MouseDown += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !PlotBounds().Contains(e.Location))
                return;

            dragPoint = ClosestPoint(e.X);
            chart.Capture = true;
            SetSpeedAt(e.Y);
        };
        chart.MouseMove += delegate(object sender, MouseEventArgs e)
        {
            if (dragPoint >= 0)
                SetSpeedAt(e.Y);
        };
        chart.MouseUp += delegate { chart.Capture = false; };
        chart.MouseCaptureChanged += delegate { dragPoint = -1; };
        layout.Controls.Add(chart, 0, 1);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = speeds.Length, RowCount = 2 };
        for (int i = 0; i < speeds.Length; i++)
        {
            int point = i;
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / speeds.Length));
            fields.Controls.Add(new Label
            {
                Text = Temperatures[i] + " °C", AutoSize = true, ForeColor = muted
            }, i, 0);
            var input = new NumericUpDown
            {
                Minimum = 0, Maximum = 100, Dock = DockStyle.Fill,
                AccessibleName = "Fan speed percent at " + Temperatures[i] + " degrees Celsius"
            };
            input.ValueChanged += delegate
            {
                if (!loading)
                    curves[fan.SelectedIndex][point] = (int)input.Value;
                chart.Invalidate();
            };
            fields.Controls.Add(input, i, 1);
            speeds[i] = input;
        }
        layout.Controls.Add(fields, 0, 2);
        layout.Controls.Add(new Label
        {
            Text = "Keep the draft, then select Apply curves in Cooling.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = muted
        }, 0, 3);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var save = new Button { Text = "Keep draft", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var reset = new Button { Text = "Reset curve", AutoSize = true };
        foreach (Button button in new[] { save, cancel, reset })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = surface;
            actions.Controls.Add(button);
        }
        save.BackColor = accent;
        save.ForeColor = background;
        save.Click += delegate
        {
            for (int i = 0; i < curves.Length; i++)
                Array.Copy(curves[i], sessionCurves[i], speeds.Length);
        };
        reset.Click += delegate
        {
            curves[fan.SelectedIndex] = ControlPanel.DefaultCurve();
            LoadCurve();
        };
        layout.Controls.Add(actions, 0, 4);
        AcceptButton = save;
        CancelButton = cancel;
        fan.SelectedIndexChanged += delegate { LoadCurve(); };
        fan.SelectedIndex = 0;
    }

    private void LoadCurve()
    {
        loading = true;
        for (int i = 0; i < speeds.Length; i++)
            speeds[i].Value = curves[fan.SelectedIndex][i];
        loading = false;
        chart.Invalidate();
    }

    private Rectangle PlotBounds()
    {
        return new Rectangle(53, 16, Math.Max(1, chart.Width - 71), Math.Max(1, chart.Height - 52));
    }

    private int PointX(Rectangle plot, int point)
    {
        return plot.Left + (Temperatures[point] - Temperatures[0]) * plot.Width
            / (Temperatures[Temperatures.Length - 1] - Temperatures[0]);
    }

    private int ClosestPoint(int x)
    {
        Rectangle plot = PlotBounds();
        int closest = 0;
        for (int i = 1; i < speeds.Length; i++)
            if (Math.Abs(x - PointX(plot, i)) < Math.Abs(x - PointX(plot, closest)))
                closest = i;
        return closest;
    }

    private void SetSpeedAt(int y)
    {
        Rectangle plot = PlotBounds();
        int percent = (int)Math.Round(100.0 * (plot.Bottom - y) / plot.Height);
        speeds[dragPoint].Value = Math.Max(0, Math.Min(100, percent));
    }

    private void DrawChart(object sender, PaintEventArgs e)
    {
        Rectangle plot = PlotBounds();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var grid = new Pen(Color.FromArgb(85, muted)))
        using (var line = new Pen(accent, 2))
        using (var fill = new SolidBrush(accent))
        {
            for (int value = 0; value <= 100; value += 25)
            {
                int y = plot.Bottom - value * plot.Height / 100;
                g.DrawLine(grid, plot.Left, y, plot.Right, y);
                TextRenderer.DrawText(g, value + "%", Font, new Point(3, y - 9), muted);
            }
            TextRenderer.DrawText(g, "35 °C", Font, new Point(plot.Left - 15, plot.Bottom + 7), muted);
            TextRenderer.DrawText(g, "95 °C", Font, new Point(plot.Right - 27, plot.Bottom + 7), muted);
            var points = new Point[speeds.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Point(PointX(plot, i), plot.Bottom - curves[fan.SelectedIndex][i] * plot.Height / 100);
            g.DrawLines(line, points);
            foreach (Point point in points)
                g.FillEllipse(fill, point.X - 4, point.Y - 4, 8, 8);
        }
    }
}
