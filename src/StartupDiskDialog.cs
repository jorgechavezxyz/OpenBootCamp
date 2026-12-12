using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ControlPanel
{
    private void ShowStartupDisk()
    {
        using (var dialog = new Form
        {
            Text = "Startup Disk", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(465, 210),
            AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            Font = Font, BackColor = Background, ForeColor = ForeColor
        })
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dialog.Controls.Add(page);
            var status = LabelFor("Checking for macOS startup volumes…", 10, Muted);
            AddRow(page, status, 67);
            var choices = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Enabled = false,
                AccessibleName = "macOS firmware boot entries"
            };
            AddRow(page, choices, 37);
            var row = ButtonRow();
            var elevated = Action("Inspect firmware as administrator");
            var restart = Action("Restart in macOS", true);
            elevated.Visible = false;
            restart.Enabled = false;
            row.Controls.Add(elevated);
            row.Controls.Add(restart);
            AddRow(page, row, 48);

            dialog.Shown += async delegate
            {
                try
                {
                    if (!StartupFirmware.UsesUefi())
                    {
                        status.Text = "Windows is not running in UEFI mode.";
                        return;
                    }
                    var partitions = await Task.Run((Func<System.Collections.Generic.HashSet<Guid>>)StartupEntry.ApplePartitions);
                    if (dialog.IsDisposed)
                        return;
                    if (partitions.Count == 0)
                    {
                        status.Text = "Windows found no APFS or HFS+ startup partition.";
                        return;
                    }
                    if (!IsAdministrator())
                    {
                        status.Text = "An Apple partition is present. Administrator access is required to inspect firmware boot options.";
                        elevated.Visible = true;
                        return;
                    }

                    var entries = await Task.Run((Func<System.Collections.Generic.List<StartupEntry>>)StartupFirmware.ReadEntries);
                    if (dialog.IsDisposed)
                        return;
                    foreach (StartupEntry entry in entries)
                        if (entry.MacLoader && partitions.Contains(entry.Partition))
                            choices.Items.Add(entry);
                    if (choices.Items.Count == 0)
                    {
                        status.Text = "No active macOS firmware entry matched an Apple partition.";
                        return;
                    }
                    choices.SelectedIndex = 0;
                    choices.Enabled = restart.Enabled = true;
                    status.Text = "The selected macOS volume will be used for one restart.";
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                        status.Text = ex.Message;
                }
            };

            elevated.Click += delegate
            {
                try
                {
                    using (Process running = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--startup-disk")
                    {
                        UseShellExecute = true, Verb = "runas"
                    }))
                        if (running != null)
                            dialog.Close();
                }
                catch (Win32Exception ex)
                {
                    status.Text = ex.NativeErrorCode == 1223 ? "Administrator prompt canceled." : ex.Message;
                }
            };
            restart.Click += async delegate
            {
                var target = choices.SelectedItem as StartupEntry;
                if (target == null || MessageBox.Show(dialog,
                    "Restart now and boot “" + target.Description + "” once? Save any open work first.",
                    "Restart in macOS", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                restart.Enabled = choices.Enabled = false;
                status.Text = "Verifying and scheduling the next boot…";
                try
                {
                    await Task.Run(() => RestartInMac(target));
                    if (!dialog.IsDisposed)
                        status.Text = "Windows accepted the restart request.";
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                    {
                        restart.Enabled = choices.Enabled = true;
                        status.Text = ex.Message;
                    }
                }
            };
            Theme.ShowLegacy(dialog, this);
        }
    }

    private static bool IsAdministrator()
    {
        using (WindowsIdentity user = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void RestartInMac(StartupEntry target)
    {
        bool queuedHere = StartupFirmware.QueueForNextBoot(target);
        try
        {
            var options = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (Process process = Process.Start(options))
            {
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new Win32Exception(process.ExitCode, "Windows rejected the restart request.");
            }
        }
        catch (Exception ex)
        {
            if (queuedHere)
                try { StartupFirmware.UnqueueFailedRestart(target); }
                catch (Exception rollback)
                {
                    throw new IOException(ex.Message + " The one-time boot option may still be queued. " + rollback.Message, ex);
                }
            throw;
        }
    }
}
