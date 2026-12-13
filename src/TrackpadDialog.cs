using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ControlPanel
{
    private void ShowTrackpadSupport()
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Trackpad driver", 480, 360))
        {
            const int M = 20, W = 440;
            Place(dialog, new Header("\uE962", "Trackpad driver"), M, 16, W, 30);
            var details = Place(dialog, new Caption("Reading the trackpad driver…", 10), M, 60, W, 112);
            Place(dialog, new Caption("Apple's driver is recommended: it works with openbootcamp's right click, force click and haptics. "
                + "The candidate below is for experiments and can make the pointer feel worse.", 9, Theme.Muted), M, 176, W, 56);
            var prepare = Place(dialog, new FlatButton("\uE896", "Save candidate"), M, 240, 140, 36);
            var backup = Place(dialog, new FlatButton("\uE8C8", "Back up driver"), M + 150, 240, 140, 36);
            var settings = Place(dialog, new FlatButton("\uE713", "Settings"), M + 300, 240, W - 300, 36);
            var status = Place(dialog, new Caption("", 9, Theme.Muted), M, 292, W - 130, 44);
            var done = Place(dialog, new FlatButton(null, "Done", true), M + W - 120, 296, 120, 36);
            done.Click += delegate { dialog.Close(); };
            prepare.Enabled = backup.Enabled = settings.Enabled = false;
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
            Theme.ShowScaled(dialog, this);
        }
    }
}
