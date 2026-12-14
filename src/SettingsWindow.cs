using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

// Temperature units, saved per user: Celsius, Fahrenheit or both side by side.
internal static class Units
{
    internal const int Celsius = 0, Fahrenheit = 1, Both = 2;
    private const string Key = @"Software\openbootcamp";
    private static int? mode;

    internal static int Mode
    {
        get
        {
            if (!mode.HasValue)
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key))
                    {
                        object v = k == null ? null : k.GetValue("TemperatureUnits");
                        mode = v is int && (int)v >= 0 && (int)v <= 2 ? (int)v : Celsius;
                    }
                }
                catch (Exception) { mode = Celsius; }
            }
            return mode.Value;
        }
        set
        {
            mode = value;
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("TemperatureUnits", value, Microsoft.Win32.RegistryValueKind.DWord); }
            catch (Exception) { }
        }
    }

    internal static double ToF(double c) { return c * 9 / 5 + 32; }

    // "45 °C", "113 °F" or "45 °C / 113 °F".
    internal static string Format(double celsius, string digits = "N0")
    {
        string c = celsius.ToString(digits, CultureInfo.CurrentCulture) + " °C";
        string f = ToF(celsius).ToString(digits, CultureInfo.CurrentCulture) + " °F";
        return Mode == Fahrenheit ? f : Mode == Both ? c + " / " + f : c;
    }

    // Axis labels on the fan curve chart.
    internal static string Axis(int celsius)
    {
        int f = (int)Math.Round(ToF(celsius));
        return Mode == Fahrenheit ? f.ToString(CultureInfo.CurrentCulture) : Mode == Both ? celsius + "/" + f : celsius.ToString(CultureInfo.CurrentCulture);
    }

    // "°C", "°F" or "°C / °F", for titles.
    internal static string Suffix { get { return Mode == Fahrenheit ? "°F" : Mode == Both ? "°C / °F" : "°C"; } }
}

internal sealed partial class ControlPanel
{
    private void ShowSettings()
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Settings", 480, 654))
        {
            const int M = 20, W = 440;
            Place(dialog, new Header("", "Settings"), M, 16, W, 30);
            int y = 62;

            Place(dialog, new Caption("Temperature units", 10, Theme.Muted), M, y, W, 22);
            y += 26;
            var units = Place(dialog, new Segmented("Celsius", "Fahrenheit", "Both"), M, y, W, 38);
            units.SelectedIndex = Units.Mode;
            units.SelectedChanged += delegate { Units.Mode = units.SelectedIndex; UpdateHero(); };
            y += 54;

            Place(dialog, new Caption("General", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            var login = Place(dialog, new Check("Start openbootcamp when I sign in"), M, y, W, 28);
            login.Checked = StartsOnLogin();
            login.Enabled = !preview;
            login.CheckedChanged += delegate { if (login.Checked != StartsOnLogin()) SetStartOnLogin(login.Checked); };
            y += 36;
            var refresh = Place(dialog, new Check("Refresh fan readings automatically"), M, y, W, 28);
            refresh.Checked = autoRefreshCooling;
            refresh.CheckedChanged += delegate { autoRefreshCooling = refresh.Checked; UpdateCoolingUi(); };   // shows Refresh when manual
            y += 36;
            var bootcamp = Place(dialog, new Check("Close Apple's Boot Camp tray app while openbootcamp runs"), M, y, W, 28);
            bootcamp.Checked = BlockBootCamp;
            bootcamp.Enabled = !preview;
            bootcamp.CheckedChanged += delegate { BlockBootCamp = bootcamp.Checked; if (BlockBootCamp) CloseConflictingApps(false); };
            y += 30;
            Place(dialog, new Caption("Its keyboard, trackpad and startup-disk options stay available here:", 9, Theme.Muted), M + 34, y, W - 34, 22);
            y += 26;
            string panel = System.IO.Path.Combine(Environment.SystemDirectory, "AppleControlPanel.exe");
            var bcp = Place(dialog, new FlatButton("\uE713", "Boot Camp Control Panel"), M + 34, y, 260, 32);
            bcp.Enabled = !preview && System.IO.File.Exists(panel);
            bcp.Click += delegate
            {
                try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(panel) { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) MessageBox.Show(dialog, ex.Message, "Boot Camp Control Panel"); }
            };
            y += 42;
            var wifi = Place(dialog, new Check("Fix Wi-Fi automatically when the driver stops responding"), M, y, W, 28);
            wifi.Checked = wifiRecoveryState == true;
            wifi.Enabled = false;   // until the service answers
            bool loading = true;
            // Ask once the window exists: the service can answer before the window has a handle, and
            // BeginInvoke on a window without one throws (that left the option greyed out for good).
            // The service handles one request at a time, so a busy moment can make one query time out:
            // try a few times before giving up.
            y += 32;
            var fixNow = Place(dialog, new FlatButton("\uE701", "Fix Wi-Fi now"), M + 34, y, 170, 32);
            var fixNote = Place(dialog, new Caption("Restarts the Wi-Fi adapter if it stopped working.", 9, Theme.Muted), M + 214, y - 2, W - 214, 40);
            fixNow.Enabled = !preview;
            fixNow.Click += delegate
            {
                fixNow.Enabled = false;
                fixNote.Text = "Restarting Wi-Fi… this can take a minute.";
                System.Threading.Tasks.Task.Run(() => PowerClient.FixWifi()).ContinueWith(t =>
                {
                    try
                    {
                        dialog.BeginInvoke((Action)delegate
                        {
                            string error = t.IsFaulted ? t.Exception.InnerException.Message : t.Result;
                            fixNote.Text = error ?? "Restarting Wi-Fi. You'll get a notification when it's done.";
                            fixNow.Enabled = true;
                        });
                    }
                    catch (InvalidOperationException) { }
                });
            };
            dialog.Shown += delegate { System.Threading.Tasks.Task.Run(() =>
            {
                for (int attempt = 0; ; attempt++)
                {
                    bool? state = PowerClient.WifiRecovery(null);
                    if (state.HasValue || attempt == 3) return state;
                    System.Threading.Thread.Sleep(700);
                }
            }).ContinueWith(t =>
            {
                if (dialog.IsDisposed) return;
                try
                {
                    dialog.BeginInvoke((Action)delegate
                    {
                        wifiRecoveryState = t.Result;
                        wifi.Checked = t.Result == true;
                        wifi.Enabled = !preview && t.Result.HasValue;
                        if (!t.Result.HasValue && !preview) wifi.Text = "Fix Wi-Fi automatically (service not responding)";
                        loading = false;
                    });
                }
                catch (InvalidOperationException) { }
            }); };
            wifi.CheckedChanged += delegate
            {
                if (loading) return;
                bool on = wifi.Checked;
                wifiRecoveryState = on;
                System.Threading.Tasks.Task.Run(() => PowerClient.WifiRecovery(on)).ContinueWith(t =>
                {
                    bool? result = t.IsFaulted ? (bool?)null : t.Result;   // a pipe error counts as refused
                    if (result == on || dialog.IsDisposed) return;
                    // The service isn't running or refused: show what is really set.
                    try
                    {
                        dialog.BeginInvoke((Action)delegate
                        {
                            loading = true;
                            wifiRecoveryState = result;
                            wifi.Checked = result == true;
                            wifi.Enabled = !preview && result.HasValue;
                            loading = false;
                            MessageBox.Show(dialog, "The openbootcamp service didn't accept the change. Make sure it is running (Tools \u2192 Diagnostic report).", "Wi-Fi");
                        });
                    }
                    catch (InvalidOperationException) { }
                });
            };
            y += 46;

            Place(dialog, new Caption("Trackpad", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            var trackpad = Place(dialog, new FlatButton("\uE962", "Right click, force click…"), M, y, 230, 36);
            Place(dialog, new Caption("Two-finger right click and macOS-style force click.", 9, Theme.Muted), M + 240, y - 4, W - 240, 44);
            trackpad.Click += delegate { ShowTrackpadSettings(dialog); };
            y += 56;

            Place(dialog, new Caption("Keyboard", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            var ambient = Place(dialog, new Check("Adjust keyboard brightness to the room's light"), M, y, W, 28);
            ambient.Checked = keyboardAuto.Checked;
            ambient.Enabled = keyboardAuto.Enabled;
            // The main window's (hidden) check carries the handler that applies and saves it.
            ambient.CheckedChanged += delegate { keyboardAuto.Checked = ambient.Checked; };
            y += 44;

            var close = Place(dialog, new FlatButton(null, "Done", true), M + W - 120, y, 120, 36);
            close.Click += delegate { dialog.Close(); };
            dialog.ClientSize = new System.Drawing.Size(dialog.ClientSize.Width, y + 56);
            Theme.ShowScaled(dialog, this);
        }
    }
}
