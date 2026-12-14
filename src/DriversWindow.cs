using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Tools → Drivers: one row per part of the Mac (see DriverCheck), problems first, and a button that
// installs what is missing with the same Apple driver installer setup uses.
internal sealed partial class ControlPanel
{
    private void ShowDrivers()
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Drivers", 720, 560))
        {
            const int M = 20, W = 680, Visible = 9;   // rows shown before the list scrolls
            var head = Place(dialog, new Header("", "Drivers"), M, 16, W, 30);
            string modelId = MacModels.Current != null ? MacModels.Current.Id : model;
            // Reading drivers changes nothing, so the list works in preview too; only installing is off.
            DriverCheck.Package package = DriverCheck.ForModel(modelId);
            head.Detail = package != null ? "Compared with Boot Camp package " + package.Id + (String.IsNullOrEmpty(package.Date) ? "" : " (" + package.Date + ")")
                : "No Apple driver list for " + modelId + " yet";
            var legend = Place(dialog, new Caption(package != null
                ? "Newer than Boot Camp is normal: Windows Update brings newer Apple drivers. Amber: older than Apple's, or Windows' generic driver where Apple has one."
                : "Showing Apple's drivers and devices without a working driver. Versions can't be compared for this model yet.", 9f, Theme.Muted), M, 52, W, 40);
            var scroll = Place(dialog, new Panel { AutoScroll = true, BackColor = Theme.Window }, M, 100, W, Visible * 40);
            // Dark scrollbar to match the window (Windows 10 1809+; older versions keep the light one).
            scroll.HandleCreated += delegate { try { SetWindowTheme(scroll.Handle, "DarkMode_Explorer", null); } catch (Exception) { } };
            var list = Place(scroll, new CheckList { Placeholder = "Reading installed drivers…", NameWidth = 130 }, 0, 0, W, 40);
            var install = Place(dialog, new FlatButton("", "Install missing drivers"), M, 100 + Visible * 40 + 14, 260, 40);
            var refresh = Place(dialog, new FlatButton("", "Check again"), M + 268, 100 + Visible * 40 + 14, 150, 40);
            var note = Place(dialog, new Caption("", 9f, Theme.Muted), M + 426, 100 + Visible * 40 + 14, W - 426, 40);
            install.Enabled = refresh.Enabled = false;

            bool touchBarOwn = touchBarPath != null;
            // Devices on a generic or older driver where Apple has one: what "Use Apple's drivers" moves.
            var amberIds = new List<string>();
            bool missingMode = true;
            Func<Task> load = async delegate
            {
                install.Enabled = refresh.Enabled = false;
                note.Text = "Reading installed drivers…";
                List<DriverCheck.Row> rows;
                try { rows = await Task.Run(() => DriverCheck.Compare(DriverCheck.Installed(), package, touchBarOwn)); }
                catch (Exception ex) { rows = new List<DriverCheck.Row> { new DriverCheck.Row { State = DriverCheck.State.Broken, Part = "Drivers", Name = "Could not read the device list", Detail = ex.Message } }; }
                if (dialog.IsDisposed) return;
                var cells = new List<string[]>();
                int broken = 0, attention = 0;
                amberIds.Clear();
                foreach (DriverCheck.Row r in rows)
                {
                    cells.Add(r.Cells());
                    if (r.State == DriverCheck.State.Broken) broken += r.Count;
                    if (r.State == DriverCheck.State.Attention) { attention += r.Count; amberIds.AddRange(r.DeviceIds); }
                }
                list.Rows = cells;
                list.Placeholder = "No Apple drivers found.";
                list.Height = Math.Max(1, cells.Count) * Theme.Si(40);
                list.Width = scroll.ClientSize.Width - (cells.Count > Visible ? SystemInformation.VerticalScrollBarWidth : 0);
                list.Invalidate();
                note.Text = broken > 0 ? broken + (broken == 1 ? " device has" : " devices have") + " no working driver."
                    : attention > 0 ? "All devices work. " + attention + " could use Apple's driver." : "All devices have working drivers.";
                // Missing drivers first; once every device works, the same button moves amber ones to Apple's.
                missingMode = broken > 0 || amberIds.Count == 0;
                install.Text = missingMode ? "Install missing drivers" : "Use Apple's drivers";
                install.Invalidate();
                bool work = missingMode ? broken > 0 : amberIds.Count > 0;
                install.Enabled = true;   // greyed but clickable when unavailable: a click says why
                install.Unavailable = !work ? "Every device has a working driver."
                    : preview ? "Installing drivers is off in preview mode."
                    : !File.Exists(DriverInstaller) ? "The Apple driver installer isn't in this copy of openbootcamp. Run setup again." : null;
                refresh.Enabled = true;
            };
            refresh.Click += async delegate { await load(); };
            install.Click += async delegate
            {
                install.Enabled = refresh.Enabled = false;
                string devices = missingMode ? null : String.Join("|", amberIds);
                note.Text = missingMode ? "Installing from Apple (can download about 1 GB)…" : "Moving " + amberIds.Count + " device(s) to Apple's drivers (can download about 1 GB)…";
                int code;
                try { code = await Task.Run(() => RunDriverInstaller(devices)); }
                catch (Exception ex) { note.Text = ex.Message; refresh.Enabled = true; return; }
                if (dialog.IsDisposed) return;
                if (code == 1223) { note.Text = "Cancelled."; refresh.Enabled = true; return; }
                await load();
                note.Text = code == 3 ? "Drivers installed. Restart Windows: more Apple devices can appear after a restart."
                    : code == 0 ? note.Text
                    : code == 2 ? "Couldn't get Apple's drivers (no internet, or the download failed its check). Details: " + DriverLog
                    : "Some drivers failed. Details: " + DriverLog;
            };
            dialog.Shown += async delegate { await load(); };
            Theme.ShowScaled(dialog, this);
        }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string app, string idList);

    private static string DriverLog { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"openbootcamp\apple-drivers.log"); } }

    private static string DriverInstaller { get { return Path.Combine(Application.StartupPath, @"tools\install-apple-drivers.ps1"); } }

    // Runs setup's Apple driver installer elevated, in a window so its progress shows. Returns its
    // exit code (0 done, 1 some failed, 2 couldn't download, 3 restart to finish), 1223 if UAC
    // was declined.
    // devices: only these (PNP device IDs, | separated), for "Use Apple's drivers"; null for every
    // device without a working driver.
    private static int RunDriverInstaller(string devices)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -ExecutionPolicy Bypass -File \"" + DriverInstaller + "\"" + (String.IsNullOrEmpty(devices) ? "" : " -Devices \"" + devices.Replace("\"", "") + "\""))
        { UseShellExecute = true, Verb = "runas" };
        try
        {
            using (Process p = Process.Start(info))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode == 1223) return 1223; throw; }
    }
}
