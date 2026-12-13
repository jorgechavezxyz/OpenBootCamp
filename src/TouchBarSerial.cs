using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// The Touch Bar display through Windows' own Microsoft-signed usbser.sys (usbser.inf), so no
// custom driver, test signing or certificate is needed. usbser copies writes into its own
// buffers, which this Mac's USB path accepts; the protocol is the same one DFRDisplayKm speaks.
internal sealed class TouchBarSerial : IDisposable
{
    internal static readonly Guid Interface = new Guid("86e0d1e0-8089-11d0-9ce4-08003e301f73");   // GUID_DEVINTERFACE_COMPORT
    private const uint Information = 0x47494e46, Ready = 0x52454459, ClearScreen = 0x434c4452, Updated = 0x5544434c;
    private static readonly byte[] Padding = BuildPadding();
    private SafeFileHandle port;
    private byte frameId;

    // The COM interface of the Touch Bar display (USB\VID_05AC&PID_8302&MI_01), or null.
    internal static string Find()
    {
        foreach (string path in TouchBarDisplay.FindInterfaces(Interface))
            if (path.IndexOf("VID_05AC&PID_8302", StringComparison.OrdinalIgnoreCase) >= 0)
                return path;
        return null;
    }

    internal static bool IsSerial(string path)
    {
        return path.EndsWith(Interface.ToString("B"), StringComparison.OrdinalIgnoreCase);
    }

    internal TouchBarSerial(string path)
    {
        port = TouchBarDisplay.Open(path, TouchBarDisplay.GenericRead | TouchBarDisplay.GenericWrite);
        try
        {
            // Reads return what has arrived (or wait up to 1 s for the first byte); writes give up after 5 s.
            var timeouts = new CommTimeouts { ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = 1000, WriteConstant = 5000 };
            if (!SetCommTimeouts(port, ref timeouts)) Fail("Set Touch Bar port timeouts");
            PurgeComm(port, 0xC);   // PURGE_TXCLEAR | PURGE_RXCLEAR
            Write(Command(Information));
            byte[] info = Read(65, 3000);
            if (BitConverter.ToUInt32(info, 0) != 0x01140000 || BitConverter.ToUInt32(info, 16) != Information
                || BitConverter.ToUInt32(info, 32) != TouchBarDisplay.Width || BitConverter.ToUInt32(info, 36) != TouchBarDisplay.Height)
                throw new IOException("The Touch Bar reported a " + BitConverter.ToUInt32(info, 32) + " x " + BitConverter.ToUInt32(info, 36)
                    + " display; openbootcamp expected " + TouchBarDisplay.Width + " x " + TouchBarDisplay.Height + " for this Mac.");
            Write(Command(Ready));
            Write(Command(ClearScreen));
            Thread.Sleep(50);
            PurgeComm(port, 0x8);
        }
        catch { port.Dispose(); throw; }
    }

    // Sends columns [x, x + columns) of an encoded frame (TouchBarDisplay layout: 16-byte header, then pixels).
    internal void Send(byte[] frame, int x, int columns)
    {
        // usbser does not end a transfer that is a whole number of 512-byte USB packets with a
        // zero-length packet, so the Touch Bar keeps waiting for more data. Widen such a region by a column.
        if ((60 + columns * TouchBarDisplay.ColumnBytes + Padding.Length) % 512 == 0)
        {
            if (x + columns < TouchBarDisplay.Width) columns++;
            else { x--; columns++; }
        }
        int count = columns * TouchBarDisplay.ColumnBytes;
        int length = 60 + count + Padding.Length;
        // One packet buffer for the session (a full frame is about 390 KB) instead of one per frame.
        if (packetBuffer == null || packetBuffer.Length < length) packetBuffer = new byte[60 + TouchBarDisplay.Width * TouchBarDisplay.ColumnBytes + Padding.Length + TouchBarDisplay.ColumnBytes];
        byte[] packet = packetBuffer;
        Array.Clear(packet, 0, 60);
        Put(packet, 0, 0x00120002);
        Put(packet, 4, 9);
        Put(packet, 12, (uint)length - 16);
        packet[16] = 1;
        frameId = (byte)(frameId >= 0xff ? 1 : frameId + 1);
        packet[18] = frameId;
        PutShort(packet, 48, x);
        PutShort(packet, 50, 0);
        PutShort(packet, 52, columns);
        PutShort(packet, 54, TouchBarDisplay.Height);
        Put(packet, 56, (uint)count);
        Buffer.BlockCopy(frame, TouchBarDisplay.HeaderSize + x * TouchBarDisplay.ColumnBytes, packet, 60, count);
        Buffer.BlockCopy(Padding, 0, packet, 60 + count, Padding.Length);
        PurgeComm(port, 0x8);   // drop any late reply so this frame's ack lines up
        Write(packet, length);
        // Wait for this frame's 40-byte ack. A missing or odd ack is logged, not fatal: the frame was written.
        try
        {
            byte[] ack = Read(40, 1500);
            if (BitConverter.ToUInt32(ack, 16) != Updated)
                TouchBarLog.Write("Serial ack key 0x" + BitConverter.ToUInt32(ack, 16).ToString("X8") + " for frame " + frameId);
        }
        catch (IOException ex) { TouchBarLog.Write("Serial ack for frame " + frameId + ": " + ex.Message); }
    }

    internal void Clear()
    {
        Write(Command(ClearScreen));
    }

    public void Dispose()
    {
        if (port != null) port.Dispose();
        port = null;
    }

    private byte[] packetBuffer;

    private void Write(byte[] data) { Write(data, data.Length); }

    private void Write(byte[] data, int length)
    {
        int written;
        if (!WriteFile(port, data, length, out written, IntPtr.Zero)) Fail("Write to the Touch Bar");
        if (written != length) throw new IOException("The Touch Bar accepted only part of the request.");
    }

    private byte[] Read(int size, int milliseconds)
    {
        var buffer = new byte[size];
        var chunk = new byte[size];
        int got = 0;
        var clock = Stopwatch.StartNew();
        while (got < size && clock.ElapsedMilliseconds < milliseconds)
        {
            int read;
            if (!ReadFile(port, chunk, size - got, out read, IntPtr.Zero)) Fail("Read from the Touch Bar");
            Buffer.BlockCopy(chunk, 0, buffer, got, read);
            got += read;
        }
        if (got < size) throw new IOException("The Touch Bar did not answer in time.");
        return buffer;
    }

    private static byte[] Command(uint key)
    {
        var data = new byte[32];
        Put(data, 0, 0x15120002);
        Put(data, 12, 16);
        Put(data, 16, key);
        Put(data, 28, 16);
        return data;
    }

    // Trailer DFRDisplayKm appends to every framebuffer update (MIT-licensed DfrDisplay.c).
    private static byte[] BuildPadding()
    {
        var p = new byte[88];
        p[12] = 0xFE; p[13] = 0xFF;
        p[28] = 0x01; p[30] = 0x08;
        p[52] = 0x02; p[54] = 0x08;
        p[76] = 0xFF; p[77] = 0xFF;
        return p;
    }

    private static void Put(byte[] b, int o, uint v) { BitConverter.GetBytes(v).CopyTo(b, o); }
    private static void PutShort(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }

    private static void Fail(string phase)
    {
        int error = Marshal.GetLastWin32Error();
        throw new Win32Exception(error, phase + ": " + new Win32Exception(error).Message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts { internal uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommTimeouts(SafeFileHandle file, ref CommTimeouts timeouts);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool PurgeComm(SafeFileHandle file, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(SafeFileHandle file, byte[] data, int length, out int written, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle file, [Out] byte[] data, int length, out int read, IntPtr overlapped);
}

// Binds the Touch Bar to Windows' own INFs (run elevated):
//   USB\VID_05AC&PID_8302 -> usb.inf "USB Composite Device" with configuration 2 selected
//   its MI_01 display     -> usbser.inf "USB Serial Device"
// Restore removes both device nodes and rescans, so Windows picks Apple's driver again.
internal static class TouchBarInboxSetup
{
    private const string Parent = @"USB\VID_05AC&PID_8302\0000000000000000";
    private static readonly Guid UsbClass = new Guid("36FC9E60-C465-11CF-8056-444553540000");
    private static readonly Guid PortsClass = new Guid("4D36E978-E325-11CE-BFC1-08002BE10318");

    // The user's own setup and Restore wait for a service repair in progress (never the other way).
    internal static string Install()
    {
        RepairFailures = 0;
        return Busy(WithDriverLock(120000, InstallLocked, null));
    }

    internal static string Restore()
    {
        RepairFailures = 0;
        return Busy(WithDriverLock(120000, RestoreLocked, null));
    }

    private static string Busy(string log)
    {
        if (log == null) throw new IOException("A Touch Bar repair is still running. Try again in a minute.");
        return log;
    }

    private static string InstallLocked()
    {
        var log = new StringBuilder();
        try { BindInbox(log); }
        catch (Exception ex)
        {
            // The first step already moved the Touch Bar off Apple's USB configuration: undo it, so a
            // failed setup can't leave the display with no driver (a black bar).
            log.AppendLine("Touch Bar setup failed: " + ex.Message + ". Undoing it.");
            try { log.AppendLine(ResetDevices()); } catch (Exception undo) { log.AppendLine("Undo failed: " + undo.Message); }
            throw new IOException(ex.Message + " Setup was undone; the Touch Bar is back on " + (DisplayWorking() ? "its previous driver." : "no driver: reinstall the Boot Camp drivers or try setup again."), ex);
        }
        try { log.AppendLine(TouchBarFnSession.Install()); }
        catch (Exception ex) { log.AppendLine("Fn key tracking unavailable: " + ex.Message); }
        try { log.AppendLine(TouchBarService.Install()); }
        catch (Exception ex) { log.AppendLine("Lock-screen service unavailable: " + ex.Message); }
        SetChosen(true);
        return log.ToString();
    }

    // HKLM Software\openbootcamp TouchBarSetup = 1 while the user wants openbootcamp's Touch Bar.
    private static void SetChosen(bool on)
    {
        try
        {
            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(@"Software\openbootcamp"))
                if (on) key.SetValue("TouchBarSetup", 1, RegistryValueKind.DWord); else key.DeleteValue("TouchBarSetup", false);
        }
        catch (Exception) { }
    }

    // TouchBarSetup = 0: the user chose Apple's Touch Bar (Restore). The service then only ever
    // repairs it with Apple's driver, never switches it to openbootcamp's.
    private static void RecordAppleChoice()
    {
        try { using (RegistryKey key = Registry.LocalMachine.CreateSubKey(@"Software\openbootcamp")) key.SetValue("TouchBarSetup", 0, RegistryValueKind.DWord); }
        catch (Exception) { }
    }

    // Driver changes from the service, setup and Restore run one at a time.
    private const string DriverMutex = @"Global\openbootcamp.TouchBarDriver";
    internal static T WithDriverLock<T>(int wait, Func<T> action, T busy)
    {
        using (var m = new Mutex(false, DriverMutex))
        {
            try { if (!m.WaitOne(wait)) return busy; } catch (AbandonedMutexException) { }
            try { return action(); }
            finally { m.ReleaseMutex(); }
        }
    }

    private static DateTime lastRepair = DateTime.MinValue;
    private const int MaxRepairFailures = 3;

    private static int RepairFailures
    {
        get { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"Software\openbootcamp")) return k == null ? 0 : Convert.ToInt32(k.GetValue("TouchBarRepairFailures", 0)); } catch (Exception) { return 0; } }
        set { try { using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"Software\openbootcamp")) k.SetValue("TouchBarRepairFailures", value, RegistryValueKind.DWord); } catch (Exception) { } }
    }

    // Problem codes of a display whose driver doesn't work: none (28), failed to start (10), can't
    // find resources or load (31, 39), stopped (43), unsigned (52, e.g. a left-over test-signed copy).
    private static bool Broken(DeviceProperties d)
    {
        int c = (int)d.ProblemCode;
        return d.DriverInfPath == null || c == 28 || c == 10 || c == 31 || c == 39 || c == 43 || c == 52;
    }

    // Run by the service (SYSTEM): a Boot Camp update, Apple Software Update or Windows Update can
    // rank Apple's Touch Bar driver above the inbox serial one and quietly put it back. If the user
    // chose openbootcamp's Touch Bar, bind the inbox drivers again (at most once an hour).
    internal static void RepairIfReverted()
    {
        WithDriverLock(0, () => { RepairIfRevertedLocked(); return true; }, false);   // setup or Restore is busy: next time
    }

    private static void RepairIfRevertedLocked()
    {
        object chosen;
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"Software\openbootcamp"))
            chosen = key == null ? null : key.GetValue("TouchBarSetup");
        int on = 0;
        try { on = Convert.ToInt32(chosen); } catch (Exception) { }
        if (DateTime.UtcNow - lastRepair < TimeSpan.FromHours(1)) return;
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01"))
        {
            if (on != 1)
            {
                // Apple's Touch Bar, but the display has no working driver (after a Boot Camp or
                // Windows update or a half-finished driver change): nothing drives it and the bar
                // stays black.
                if (!Broken(d)) { if (RepairFailures != 0) RepairFailures = 0; return; }
                if (RepairFailures >= MaxRepairFailures) return;   // logged when it gave up
                lastRepair = DateTime.UtcNow;
                TouchBarLog.Write("Touch Bar display has no working driver (" + d + ", problem " + d.ProblemCode + ").");
                RepairDriverless(chosen != null);
                return;
            }
            bool serial = d.DriverInfPath != null && d.DriverInfPath.Equals("usbser.inf", StringComparison.OrdinalIgnoreCase);
            if (serial) return;
            lastRepair = DateTime.UtcNow;
            TouchBarLog.Write("Touch Bar driver was replaced (" + d + "); setting it up again.");
            var log = new StringBuilder();
            try { BindInbox(log); TouchBarLog.Write("Touch Bar repaired."); }
            catch (Exception ex) { TouchBarLog.Write("Touch Bar repair failed: " + ex.Message + " " + log); }
            return;
        }
        // No display interface at all: the Touch Bar sits in its plain keyboard configuration (Apple's
        // AppleDFR or Windows' HID driver on the parent) and, without Apple's display driver to switch it
        // over, nothing ever draws on it.
        // (Only when the user hasn't chosen Apple's Touch Bar: then there's nothing to repair it with.)
        if (chosen == null && RepairFailures < MaxRepairFailures && ParentPresent() && AppleDriverInStore() == null)
        {
            lastRepair = DateTime.UtcNow;
            TouchBarLog.Write("Touch Bar has no display interface and Apple's display driver isn't installed.");
            RepairDriverless(false);
        }
    }

    private static bool ParentPresent()
    {
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302"))
            if (d.InstanceId.Equals(Parent, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // The display has no driver and openbootcamp's Touch Bar isn't chosen. First choice: Apple's own
    // driver, if Windows has it (reset the devices so Windows picks it again, then bind it directly).
    // If that isn't possible, openbootcamp's own Touch Bar (Windows' built-in drivers, a layout that
    // looks like the standard one): a working bar is better than a black one.
    // Test on a real Mac (elevated): reset the Touch Bar devices, which on a Mac without Apple's
    // driver leaves the display with none (as reported in issue #1), then run the repair.
    internal static string RepairTest()
    {
        var s = new StringBuilder();
        s.AppendLine("Apple driver in store: " + (AppleDriverInStore() ?? "none"));
        lastRepair = DateTime.MinValue;
        RepairIfReverted();
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01")) s.AppendLine("After repair: " + d + " problem " + d.ProblemCode);
        s.AppendLine("Display working: " + DisplayWorking());
        return s.ToString();
    }

    private static void RepairDriverless(bool appleOnly)
    {
        if (AppleDriverInStore() != null)
        {
            try
            {
                // A display that has a driver which won't load only needs Apple's bound again.
                if (!DisplayPresent() || !HasDriver()) TouchBarLog.Write(ResetDevices());
                TouchBarLog.Write(EnsureApple());
            }
            catch (RestartPendingException ex) { TouchBarLog.Write(ex.Message); return; }
            catch (Exception ex) { TouchBarLog.Write("Apple Touch Bar driver: " + ex.Message); }
            if (DisplayWorking()) { TouchBarLog.Write("Touch Bar repaired with Apple's driver."); RepairFailures = 0; return; }
        }
        else TouchBarLog.Write("Apple's Touch Bar driver isn't installed in Windows.");
        if (appleOnly)
        {
            // The user chose Apple's Touch Bar: don't switch it to openbootcamp's behind their back.
            Failed("Reinstall the Boot Camp drivers, or set up openbootcamp's Touch Bar.");
            return;
        }
        TouchBarLog.Write("Setting up openbootcamp's Touch Bar instead.");
        var log = new StringBuilder();
        try
        {
            BindInbox(log);
            try { log.AppendLine(TouchBarFnSession.Install()); } catch (Exception ex) { log.AppendLine("Fn key tracking unavailable: " + ex.Message); }
            SetChosen(true);   // from now on the regular repair keeps it bound
            RepairFailures = 0;
            TouchBarLog.Write("Touch Bar repaired with openbootcamp's driver. " + log.ToString().Replace(Environment.NewLine, " "));
        }
        catch (RestartPendingException ex) { TouchBarLog.Write(ex.Message); }
        catch (Exception ex)
        {
            TouchBarLog.Write("Touch Bar repair: " + ex.Message + " " + log.ToString().Replace(Environment.NewLine, " "));
            try { TouchBarLog.Write(ResetDevices()); } catch (Exception) { }
            Failed("Run Touch Bar setup in openbootcamp, or reinstall the Boot Camp drivers.");
        }
    }

    // After a few failed tries the service stops resetting the devices (each reset briefly drops the
    // Touch Bar's keys) until a repair or setup succeeds.
    private static void Failed(string advice)
    {
        int n = RepairFailures + 1;
        RepairFailures = n;
        TouchBarLog.Write("Touch Bar repair failed (" + n + " of " + MaxRepairFailures + "). " + advice
            + (n >= MaxRepairFailures ? " Not trying again automatically." : ""));
    }

    private static bool HasDriver()
    {
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01")) return d.DriverInfPath != null;
        return false;
    }

    // Removes the Touch Bar's USB devices (and openbootcamp's configuration switch with them) and lets
    // Windows find them again, so it picks the best driver it has.
    private static string ResetDevices()
    {
        var log = new StringBuilder();
        bool restart = false;
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_"))
        {
            PnpResult r = PnpUtil.Run("/remove-device " + PnpUtil.Quote(d.InstanceId));
            restart |= NeedsRestart(r);
            log.AppendLine(r.Output);
        }
        PnpResult p = PnpUtil.Run("/remove-device " + PnpUtil.Quote(Parent));
        restart |= NeedsRestart(p);
        log.AppendLine(p.Output);
        // A device still open (by the app or the service) is only removed at the next restart: until
        // then it is gone and nothing can be bound to it. Stop here; after the restart Windows finds it
        // fresh and the service's repair runs.
        if (restart)
        {
            TouchBarLog.Write("Touch Bar reset needs a restart to finish. " + log.ToString().Replace(Environment.NewLine, " "));
            throw new RestartPendingException("Windows needs a restart to finish resetting the Touch Bar. Restart Windows, then " + (ServiceInstalled() ? "openbootcamp's service repairs it." : "run Touch Bar setup or reinstall the Boot Camp drivers if it's still black."));
        }
        log.AppendLine(PnpUtil.Run("/scan-devices").Output);
        for (int i = 0; i < 20 && !DisplayPresent(); i++) Thread.Sleep(500);
        return log.ToString().Trim();
    }

    // 3010 = ERROR_SUCCESS_REBOOT_REQUIRED; the text check covers pnputil versions that exit 0.
    private static bool NeedsRestart(PnpResult r)
    {
        return r.ExitCode == 3010 || (r.Output ?? "").IndexOf("reboot", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool ServiceInstalled()
    {
        try { using (var s = new System.ServiceProcess.ServiceController(TouchBarService.Name)) { var st = s.Status; return true; } }
        catch (Exception) { return false; }
    }

    private static bool DisplayPresent()
    {
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01")) return true;
        return false;
    }

    // The display interface is there and has a working driver.
    internal static bool DisplayWorking()
    {
        foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01"))
            return d.DriverInfPath != null && d.ProblemCode == 0;
        return false;
    }

    // An Apple-signed Touch Bar display INF in the driver store, or null.
    private static string cachedAppleInf;
    private static DateTime cachedStoreStamp;
    private static string AppleDriverInStore()
    {
        string store = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
        try
        {
            // The store only changes when a driver is added or removed: scan again only then.
            DateTime stamp = Directory.GetLastWriteTimeUtc(store);
            if (stamp == cachedStoreStamp) return cachedAppleInf;
            cachedAppleInf = ScanStore(store);
            cachedStoreStamp = stamp;
            return cachedAppleInf;
        }
        catch (Exception) { return null; }
    }

    private static string ScanStore(string store)
    {
        try
        {
            foreach (string dir in Directory.GetDirectories(store, "*dfr*"))
                foreach (string inf in Directory.GetFiles(dir, "*.inf"))
                {
                    string text = File.ReadAllText(inf);
                    if (text.IndexOf("PID_8302&MI_01", StringComparison.OrdinalIgnoreCase) >= 0
                        && System.Text.RegularExpressions.Regex.IsMatch(text, @"(?im)^\s*\w*(Provider|Mfg|Manufacturer)\w*\s*=\s*""?Apple"))
                        return inf;
                }
        }
        catch (Exception) { }
        return null;
    }

    private static void BindInbox(StringBuilder log)
    {
        string inf = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\INF\";
        log.AppendLine(Bind(Parent, UsbClass, inf + "usb.inf", "Composite"));
        using (RegistryKey key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Enum\" + Parent + @"\Device Parameters"))
            key.SetValue("OriginalConfigurationValue", 1, RegistryValueKind.DWord);
        log.AppendLine(PnpUtil.Run("/restart-device " + PnpUtil.Quote(Parent)).Output);
        string child = null;
        for (int i = 0; i < 40 && child == null; i++)
        {
            Thread.Sleep(500);
            foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01"))
                child = d.InstanceId;
        }
        if (child == null) throw new IOException("The Touch Bar display interface did not appear after switching its USB configuration.");
        log.AppendLine(Bind(child, PortsClass, inf + "usbser.inf", "Serial"));
    }

    private static string RestoreLocked()
    {
        var log = new StringBuilder();
        SetChosen(false);
        RecordAppleChoice();
        try { log.AppendLine(TouchBarService.Remove()); } catch (Exception ex) { log.AppendLine(ex.Message); }
        try { log.AppendLine(TouchBarFnSession.Remove()); } catch (Exception ex) { log.AppendLine(ex.Message); }
        log.AppendLine(ResetDevices());
        try { log.AppendLine(EnsureApple()); } catch (Exception ex) { log.AppendLine("Apple driver check: " + ex.Message); }
        return log.ToString();
    }

    // After the rescan Windows ranks every Touch Bar driver in the store. A test-signed copy left
    // from experiments can win and never load, leaving the bar black, so check what was chosen and
    // bind Apple's own signed INF when it isn't Apple's driver.
    private static string EnsureApple()
    {
        DeviceProperties display = null;
        for (int i = 0; i < 20 && display == null; i++)
        {
            Thread.Sleep(500);
            foreach (DeviceProperties d in DeviceProperties.FindPresent(@"USB\VID_05AC&PID_8302&MI_01")) display = d;
        }
        if (display == null) return "Touch Bar display interface not present after rescan.";
        bool apple = display.DriverProvider != null && display.DriverProvider.IndexOf("Apple", StringComparison.OrdinalIgnoreCase) >= 0;
        if (apple && display.ProblemCode == 0) return "Touch Bar display: " + display;
        string store = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
        foreach (string dir in Directory.GetDirectories(store, "*dfr*"))
        foreach (string inf in Directory.GetFiles(dir, "*.inf"))
        {
            string text = File.ReadAllText(inf);
            if (text.IndexOf("PID_8302&MI_01", StringComparison.OrdinalIgnoreCase) < 0) continue;   // not the display's INF (AppleDFR.inf is the parent's)
            var provider = System.Text.RegularExpressions.Regex.Match(text, @"(?im)^\s*Provider\s*=\s*(.+)$");
            var cls = System.Text.RegularExpressions.Regex.Match(text, @"(?im)^\s*ClassGuid\s*=\s*(\{[0-9a-f-]+\})");
            // The provider is usually a %string% token: accept the INF when Apple names it anywhere in its Strings.
            if (!cls.Success || (provider.Value.IndexOf("Apple", StringComparison.OrdinalIgnoreCase) < 0
                && !System.Text.RegularExpressions.Regex.IsMatch(text, @"(?im)^\s*\w*(Provider|Mfg|Manufacturer)\w*\s*=\s*""?Apple"))) continue;
            try { return "Touch Bar display was on " + display + "; " + Bind(display.InstanceId, new Guid(cls.Groups[1].Value), inf, ""); }
            catch (Exception ex) { TouchBarLog.Write("Apple Touch Bar driver from " + inf + ": " + ex.Message); }
        }
        return "Touch Bar display is not on Apple's driver (" + display + ") and no Apple-signed copy was found to bind.";
    }

    private static string Bind(string instance, Guid cls, string inf, string match)
    {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        try
        {
            var d = new DEVINFO { Size = Marshal.SizeOf(typeof(DEVINFO)) };
            if (!SetupDiOpenDeviceInfo(set, instance, IntPtr.Zero, 0, ref d)) throw new Win32Exception();
            byte[] g = Encoding.Unicode.GetBytes(cls.ToString("B").ToUpperInvariant() + "\0");
            if (!SetupDiSetDeviceRegistryProperty(set, ref d, 8, g, (uint)g.Length)) throw new Win32Exception();   // SPDRP_CLASSGUID
            d.Class = cls;
            var p = new INSTALLPARAMS { Size = Marshal.SizeOf(typeof(INSTALLPARAMS)) };
            if (!SetupDiGetDeviceInstallParams(set, ref d, ref p)) throw new Win32Exception();
            p.Flags |= 0x10000;     // DI_ENUMSINGLEINF
            p.FlagsEx |= 0x800;     // DI_FLAGSEX_ALLOWEXCLUDEDDRVS
            p.DriverPath = inf;
            if (!SetupDiSetDeviceInstallParams(set, ref d, ref p)) throw new Win32Exception();
            if (!SetupDiBuildDriverInfoList(set, ref d, 1)) throw new Win32Exception();
            var di = new DRVINFO { Size = Marshal.SizeOf(typeof(DRVINFO)) };
            for (int i = 0; SetupDiEnumDriverInfo(set, ref d, 1, i, ref di); i++)
            {
                if (di.Description.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool reboot;
                    if (!DiInstallDevice(IntPtr.Zero, set, ref d, ref di, 0, out reboot)) throw new Win32Exception();
                    return "Installed '" + di.Description + "' from " + inf + (reboot ? " (restart requested)" : "");
                }
                di = new DRVINFO { Size = Marshal.SizeOf(typeof(DRVINFO)) };
            }
            throw new IOException("Windows' " + Path.GetFileName(inf) + " has no '" + match + "' driver.");
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct DEVINFO { public int Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct INSTALLPARAMS
    {
        public int Size; public uint Flags; public uint FlagsEx; public IntPtr Parent; public IntPtr InstallMsgHandler; public IntPtr InstallMsgHandlerContext;
        public IntPtr FileQueue; public UIntPtr ClassInstallReserved; public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)] private struct DRVINFO
    {
        public int Size; public uint DriverType; public UIntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
        public long DriverDate; public ulong DriverVersion;
    }
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr g, IntPtr h);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiOpenDeviceInfo(IntPtr s, string id, IntPtr h, uint f, ref DEVINFO d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInstallParams(IntPtr s, ref DEVINFO d, ref INSTALLPARAMS p);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetDeviceInstallParams(IntPtr s, ref DEVINFO d, ref INSTALLPARAMS p);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiBuildDriverInfoList(IntPtr s, ref DEVINFO d, uint type);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiEnumDriverInfo(IntPtr s, ref DEVINFO d, uint type, int i, ref DRVINFO di);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetDeviceRegistryProperty(IntPtr s, ref DEVINFO d, uint p, byte[] v, uint n);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool DiInstallDevice(IntPtr hwnd, IntPtr s, ref DEVINFO d, ref DRVINFO di, uint f, out bool reboot);
}

// Runs TouchBarInboxSetup in an elevated copy of T2 Control and reports the result.
internal static class TouchBarDriverSetup
{
    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "T2Control-TouchBarSetup.log");

    // Returns null on success, or a message.
    internal static string Launch(bool install)
    {
        try
        {
            using (Process p = Process.Start(new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath,
                install ? "--touch-bar-setup" : "--touch-bar-restore") { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit();
                if (p.ExitCode == 0) return null;
            }
        }
        catch (Win32Exception ex) { return ex.NativeErrorCode == 1223 ? "Setup was cancelled." : ex.Message; }
        string detail = "";
        try { detail = File.ReadAllText(LogPath); } catch (IOException) { }
        string[] lines = detail.Trim().Split('\n');
        return "Touch Bar setup failed. " + lines[lines.Length - 1].Trim();
    }

    internal static int RunElevated(string mode)
    {
        try
        {
            string log = mode == "service" ? TouchBarService.Install() : mode == "fn" ? TouchBarFnSession.Install() : mode == "install" ? TouchBarInboxSetup.Install() : TouchBarInboxSetup.Restore();
            File.WriteAllText(LogPath, log);
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(LogPath, ex.ToString() + Environment.NewLine + ex.Message); } catch (IOException) { }
            return 1;
        }
    }
}

// Small append-only diagnostics log: %TEMP%\T2Control-TouchBar.log (trimmed when it passes 256 KB).
internal static class TouchBarLog
{
    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "T2Control-TouchBar.log");
    private static readonly object Sync = new object();

    internal static void Write(string message)
    {
        Trace.WriteLine("Touch Bar: " + message);
        try
        {
            lock (Sync)
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 256 * 1024) File.Delete(LogPath);
                File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

// Windows put a device removal off until the next restart: nothing more can be done until then.
internal sealed class RestartPendingException : IOException
{
    internal RestartPendingException(string message) : base(message) { }
}
