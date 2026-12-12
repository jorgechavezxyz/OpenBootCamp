using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ControlPanel
{
    private void ShowTrackpadSupport()
    {
        using (var dialog = new Form
        {
            Text = "Trackpad", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(486, 275),
            AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            Font = Font, BackColor = Background, ForeColor = ForeColor
        })
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dialog.Controls.Add(page);
            var details = LabelFor("Reading the trackpad driver…", 10, Color.WhiteSmoke);
            AddRow(page, details, 112);
            var status = LabelFor("", 10, Muted);
            var row = ButtonRow();
            var prepare = Action("Save candidate");
            var backup = Action("Back up driver");
            var settings = Action("Windows settings");
            prepare.Enabled = backup.Enabled = settings.Enabled = false;
            row.Controls.Add(prepare);
            row.Controls.Add(backup);
            row.Controls.Add(settings);
            AddRow(page, row, 48);
            AddRow(page, status, 61);
            TrackpadPackage current = null;

            dialog.Shown += async delegate
            {
                try
                {
                    current = await Task.Run((Func<TrackpadPackage>)TrackpadPackage.Detect);
                    if (dialog.IsDisposed)
                        return;
                    details.Text = current == null ? "No supported trackpad found. This tool is for the USB trackpad of the 13-inch 2018–2019 MacBook Pro (A1989); other Macs keep Apple's Boot Camp trackpad driver."
                        : current.Report + Environment.NewLine + "Candidate: Microsoft-signed upstream Precision Touchpad driver.";
                    prepare.Enabled = settings.Enabled = current != null;
                    backup.Enabled = current != null && !String.IsNullOrWhiteSpace(current.Inf);
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                        details.Text = ex.Message;
                }
            };

            Func<string, Action<string>, Task> archive = async (name, write) =>
            {
                using (var picker = new SaveFileDialog { Filter = "ZIP archive|*.zip", FileName = name })
                {
                    if (picker.ShowDialog(dialog) != DialogResult.OK)
                        return;
                    string path = picker.FileName;
                    prepare.Enabled = backup.Enabled = false;
                    status.Text = "Preparing archive…";
                    try
                    {
                        await Task.Run(() => write(path));
                        if (!dialog.IsDisposed)
                            status.Text = "Archive saved.";
                    }
                    catch (Exception ex)
                    {
                        if (!dialog.IsDisposed)
                            status.Text = ex.Message;
                    }
                    finally
                    {
                        if (!dialog.IsDisposed)
                        {
                            prepare.Enabled = true;
                            backup.Enabled = !String.IsNullOrWhiteSpace(current.Inf);
                        }
                    }
                }
            };
            prepare.Click += async delegate { await archive("Apple Precision Touchpad signed candidate.zip", TrackpadPackage.SaveCandidate); };
            backup.Click += async delegate { await archive("Apple Trackpad current driver backup.zip", current.BackUp); };
            settings.Click += delegate
            {
                try { using (Process.Start(new ProcessStartInfo("ms-settings:devices-touchpad") { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception ex) { status.Text = ex.Message; }
            };
            Theme.ShowLegacy(dialog, this);
        }
    }
}
