using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

// Installs the pinned Equalizer APO silently, attaches it to the built-in speakers only and writes
// the converted KAIT2EN profile. Runs elevated ("--speaker-setup on|off"). Everything is downloaded
// from the official source inside the elevated process and hash-checked there.
internal static class SpeakerSetup
{
    private const string ApoUrl = "https://sourceforge.net/projects/equalizerapo/files/1.4.2/EqualizerAPO-x64-1.4.2.exe/download";
    private const string ApoHash = "7403BE7427BBE1936A40DDED082829B6E217FC4F5990FEE5CBA501F0AE055AFA";
    private const string Render = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    private const string Children = @"SOFTWARE\EqualizerAPO\Child APOs";
    // Equalizer APO's stream (SFX) and mode (MFX) effect CLSIDs, as its Device Selector writes them.
    private const string Sfx = "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";
    private const string Mfx = "{EC1CC9CE-FAED-4822-828A-82A81A6F018F}";
    private const string Fx = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},";
    private static readonly int[] Slots = { 1, 2, 5, 6, 7 };
    private const string Marker = "Include: openbootcamp-speakers.txt";
    // Present when openbootcamp installed Equalizer APO, so turning tuning off only removes our copy.
    private const string Owned = "installed-by-openbootcamp.txt";

    internal static string Folder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO"); }
    }

    internal static bool Installed { get { return File.Exists(Path.Combine(Folder, "EqualizerAPO.dll")); } }

    // On: Equalizer APO is attached to the speakers and its config includes our profile.
    internal static bool Active
    {
        get
        {
            try
            {
                string ep = Speakers();
                if (ep == null || !Installed) return false;
                using (var fx = Registry.LocalMachine.OpenSubKey(Render + "\\" + ep + @"\FxProperties"))
                    if (fx == null || !String.Equals(fx.GetValue(Fx + "5") as string, Sfx, StringComparison.OrdinalIgnoreCase)) return false;
                string config = Path.Combine(Folder, @"config\config.txt");
                return File.Exists(config) && File.ReadAllText(config).Contains(Marker);
            }
            catch (Exception) { return false; }
        }
    }

    // The built-in speakers' endpoint id: an active render endpoint named "Speakers" on Apple's driver.
    internal static string Speakers()
    {
        using (var render = Registry.LocalMachine.OpenSubKey(Render))
        {
            if (render == null) return null;
            foreach (string id in render.GetSubKeyNames())
                using (var key = render.OpenSubKey(id))
                using (var props = render.OpenSubKey(id + @"\Properties"))
                {
                    if (key == null || props == null) continue;
                    if (!(key.GetValue("DeviceState") is int) || (int)key.GetValue("DeviceState") != 1) continue;
                    string name = props.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string;
                    string driver = props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
                    if (String.Equals(name, "Speakers", StringComparison.OrdinalIgnoreCase) && driver != null && driver.IndexOf("Apple", StringComparison.OrdinalIgnoreCase) >= 0)
                        return id;
                }
        }
        return null;
    }

    internal static int RunElevated(string mode)
    {
        try
        {
            if (mode == "on") On(); else Off();
            return 0;
        }
        catch (Exception e)
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "openbootcamp-speakers-error.txt"), e.Message); } catch (Exception) { }
            return 1;
        }
    }

    // Service check (start, wake, periodic): Windows updates and audio driver reinstalls rewrite
    // the speakers' effect slots, which silently drops Equalizer APO. If tuning was on, attach it
    // again. Never replaces another effect, and does nothing if tuning is off.
    internal static void Repair()
    {
        if (!Installed) return;
        string config = Path.Combine(Folder, @"config\config.txt");
        if (!File.Exists(config) || !File.ReadAllText(config).Contains(Marker)) return;
        if (!File.Exists(Path.Combine(Folder, @"config\openbootcamp-speakers.txt"))) return;
        string ep = Speakers();
        if (ep == null) return;
        using (var fx = Registry.LocalMachine.OpenSubKey(Render + "\\" + ep + @"\FxProperties"))
            if (fx != null && String.Equals(fx.GetValue(Fx + "5") as string, Sfx, StringComparison.OrdinalIgnoreCase)) return;
        Attach(ep);
        RestartAudio();
        TouchBarLog.Write("Speaker tuning: attached Equalizer APO to the speakers again.");
    }

    private static void On()
    {
        string model = MacModels.Identifier();
        if (!SpeakerTuning.Supported(model)) throw new NotSupportedException("No speaker profile for " + model + ".");
        string ep = Speakers();
        if (ep == null) throw new InvalidOperationException("The built-in speakers were not found.");
        if (!Installed) InstallApo();
        string config = Path.Combine(Folder, "config");
        Directory.CreateDirectory(config);
        SpeakerTuning.Prepare(model, config);
        string main = Path.Combine(config, "config.txt");
        string backup = Path.Combine(config, "config-before-openbootcamp.txt");
        if (File.Exists(main) && !File.Exists(backup) && !File.ReadAllText(main).Contains(Marker)) File.Copy(main, backup);
        File.WriteAllText(main, "# Written by openbootcamp: Mac speaker tuning.\r\n" + Marker + "\r\n");
        Attach(ep);
        RestartAudio();
    }

    private static void Off()
    {
        string ep = Speakers();
        if (ep != null) Detach(ep);
        string config = Path.Combine(Folder, "config");
        string main = Path.Combine(config, "config.txt"), backup = Path.Combine(config, "config-before-openbootcamp.txt");
        if (File.Exists(backup)) File.Copy(backup, main, true);
        else if (File.Exists(main) && File.ReadAllText(main).Contains(Marker)) File.WriteAllText(main, "");
        foreach (string f in Directory.Exists(config) ? Directory.GetFiles(config, "openbootcamp-speakers*") : new string[0]) File.Delete(f);
        if (File.Exists(backup)) File.Delete(backup);
        RestartAudio();
        string uninstaller = Path.Combine(Folder, "Uninstall.exe");
        if (File.Exists(uninstaller) && File.Exists(Path.Combine(Folder, Owned)))
        {
            // "_?=" runs the NSIS uninstaller in place so we can wait for it; it then leaves only
            // itself and our marker behind.
            using (var p = Process.Start(new ProcessStartInfo(uninstaller, "/S _?=" + Folder) { UseShellExecute = false, CreateNoWindow = true }))
                p.WaitForExit(120000);
            try { Directory.Delete(Folder, true); } catch (Exception) { }
        }
    }

    private static void InstallApo()
    {
        byte[] installer = CoolingSetup.DownloadPinned(ApoUrl, "EqualizerAPO-x64-1.4.2.exe", ApoHash, "Equalizer APO installer");
        // Elevated temp folder (admin-only), so nothing unprivileged can swap the file.
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "openbootcamp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "EqualizerAPO-x64-1.4.2.exe");
        try
        {
            File.WriteAllBytes(path, installer);
            using (var pin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var copy = new byte[pin.Length];
                int read = 0;
                while (read < copy.Length) { int n = pin.Read(copy, read, copy.Length - read); if (n <= 0) break; read += n; }
                CoolingSetup.Verify(copy, ApoHash, "Equalizer APO installer");
                using (var p = Process.Start(new ProcessStartInfo(path, "/S") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir }))
                {
                    // Even with /S the installer opens its Device Selector and waits for it. We attach
                    // the speakers ourselves, so close it as soon as it appears.
                    var watch = Stopwatch.StartNew();
                    while (!p.WaitForExit(250))
                    {
                        KillSelector();
                        if (watch.Elapsed.TotalMinutes > 5) throw new TimeoutException("Equalizer APO setup did not finish.");
                    }
                }
            }
            KillSelector();
            if (!Installed) throw new InvalidOperationException("Equalizer APO did not install.");
            File.WriteAllText(Path.Combine(Folder, Owned), "Equalizer APO 1.4.2, installed by openbootcamp for Mac speaker tuning.\r\n");
            // Keep it out of sight: no Start menu entries.
            string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Equalizer APO");
            if (Directory.Exists(menu)) Directory.Delete(menu, true);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    // Same registry changes Equalizer APO's Device Selector makes: remember the slots' original
    // values under Child APOs, then put Equalizer APO in the SFX and MFX slots.
    private static void Attach(string ep)
    {
        // Administrators may only set values here (the audio services own the key).
        using (var fx = FxKey(ep))
        {
            if (fx == null) throw new InvalidOperationException("The speakers have no effects key.");
            string sfx = fx.GetValue(Fx + "5") as string, mfx = fx.GetValue(Fx + "7") as string;
            bool ours = String.Equals(sfx, Sfx, StringComparison.OrdinalIgnoreCase);
            if (!ours)
            {
                if ((sfx != null && sfx != Sfx) || (mfx != null && mfx != Mfx))
                    throw new InvalidOperationException("The speakers already have another audio effect. Use Equalizer APO's Device Selector instead.");
                using (var child = Registry.LocalMachine.CreateSubKey(Children + "\\" + ep))
                {
                    foreach (int slot in Slots)
                    {
                        object v = fx.GetValue(Fx + slot);
                        child.SetValue(Fx + slot, v as string ?? "!VALUE");
                    }
                    child.SetValue("PreMixChild", ""); child.SetValue("PostMixChild", "");
                    child.SetValue("AllowSilentBufferModification", "false"); child.SetValue("Version", "2");
                }
            }
            fx.SetValue(Fx + "5", Sfx);
            fx.SetValue(Fx + "7", Mfx);
        }
    }

    private static void Detach(string ep)
    {
        using (var fx = FxKey(ep))
        using (var child = Registry.LocalMachine.OpenSubKey(Children + "\\" + ep))
        {
            if (fx == null) return;
            foreach (int slot in Slots)
            {
                string saved = child == null ? null : child.GetValue(Fx + slot) as string;
                string now = fx.GetValue(Fx + slot) as string;
                bool apo = String.Equals(now, Sfx, StringComparison.OrdinalIgnoreCase) || String.Equals(now, Mfx, StringComparison.OrdinalIgnoreCase);
                if (saved != null && saved != "!VALUE") fx.SetValue(Fx + slot, saved);
                else if (apo) fx.DeleteValue(Fx + slot, false);
            }
        }
        Registry.LocalMachine.DeleteSubKeyTree(Children + "\\" + ep, false);
    }

    private static void KillSelector()
    {
        foreach (var ds in Process.GetProcessesByName("DeviceSelector"))
            using (ds)
                try
                {
                    if (ds.MainModule.FileName.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) ds.Kill();
                }
                catch (Exception) { }
    }

    private static RegistryKey FxKey(string ep)
    {
        return Registry.LocalMachine.OpenSubKey(Render + "\\" + ep + @"\FxProperties",
            RegistryKeyPermissionCheck.ReadWriteSubTree,
            System.Security.AccessControl.RegistryRights.SetValue | System.Security.AccessControl.RegistryRights.QueryValues);
    }

    private static void RestartAudio()
    {
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe"), "stop Audiosrv /y") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(30000);
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe"), "start Audiosrv") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(30000);
    }
}
