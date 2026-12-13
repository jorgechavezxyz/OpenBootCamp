using System.Collections.Generic;
using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// CPU package power limits (TDP). The service (LocalSystem) owns the hardware: it writes
// MSR_PKG_POWER_LIMIT (0x610) through the signed PawnIO driver and its IntelMSR module, so
// neither Test Mode nor an administrator prompt is needed. The signed-in app talks to it over
// the pipe \\.\pipe\openbootcamp.power.
//
// Apple's firmware leaves PL1 = 100 W / PL2 = 125 W in both the MSR and the MCHBAR mirror (0x59A0),
// and the CPU uses the lower of the two, so lowering the MSR value takes effect directly.
internal sealed class PowerState
{
    internal bool Available;
    internal string Error;
    internal double Pl1, Pl2;          // watts currently in the register
    internal double Watts = -1;        // measured package power, -1 if unknown
    internal double OriginalPl1, OriginalPl2;
    internal double RatedTdp;          // the CPU's rated power (MSR_PKG_POWER_INFO), 0 if unknown
}

internal static class PowerPresets
{
    internal static readonly string[] Names = { "Quiet", "Balanced", "Turbo" };
    // Per model (MacModels): a 13-inch MacBook Pro gets 12/20, 28/40, 45/64 W; a 16-inch 25/45, 45/90, 65/107 W...
    internal static int[][] Limits { get { return MacModels.Power.Presets; } }
    internal static int MinWatts { get { return MacModels.Power.MinPl1; } }
    internal static int MaxWatts { get { return MacModels.Power.MaxPl2; } }
    internal static int MaxSustained { get { return MacModels.Power.MaxPl1; } }

    internal static int Match(PowerState s)
    {
        if (s == null || !s.Available) return -1;
        for (int i = 0; i < Limits.Length; i++)
            if (Math.Abs(s.Pl1 - Limits[i][0]) < 0.5 && Math.Abs(s.Pl2 - Limits[i][1]) < 0.5) return i;
        return Limits.Length;   // custom
    }
}

// ───────────────────────── Service side ─────────────────────────

internal sealed class PowerLimitsService : IDisposable
{
    internal const string PipeName = "openbootcamp.power";
    private const string ModuleHash = "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12";
    // PawnIO's signed IntelMCHBAR module (PawnIO.Modules 0.2.12): read-only use, to watch the firmware's
    // own memory-mapped power limit (MCHBAR 0x59A0). The CPU obeys the lower of it and MSR 0x610.
    private const string MchbarHash = "3F82B832D99B4AAC37D2A20FDB7C9BAA2A3BC0488612C9019C9484EB0E8A6EAE";
    private SafeFileHandle mchbar;
    private bool mchbarFailed;
    private double firmwarePl1 = -1, firmwarePl2 = -1;   // -1: unknown
    private bool prochotSeen, firmwareBelowLogged;
    private const uint PawnType = 41394u << 16, LoadModule = PawnType | (0x821u << 2), Execute = PawnType | (0x841u << 2);
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "openbootcamp");
    private static readonly string SettingsPath = Path.Combine(Folder, "power.txt");

    private readonly object gate = new object();
    private readonly ManualResetEvent stop = new ManualResetEvent(false);
    private Thread pipeThread, sampleThread;
    private SafeFileHandle driver;
    private string error;
    private double powerUnit = 0.125, energyUnit = 1.0 / 16384;
    private ulong original;
    private bool haveOriginal;
    private double wanted1, wanted2;   // 0 = leave as found
    private volatile bool checkSaved;  // saved limits not yet checked against this CPU's range (its rating wasn't readable yet)
    private double watts = -1;

    internal static PowerLimitsService Start()
    {
        var s = new PowerLimitsService();
        lock (s.gate) s.Open();   // reads the rated TDP first, so saved limits are checked against the right range
        s.LoadSettings();
        s.ApplyWanted();
        System.Threading.ThreadPool.QueueUserWorkItem(delegate { lock (s.chargeGate) ChargeLimit.Reapply(); });
        s.pipeThread = new Thread(s.Serve) { IsBackground = true, Name = "Power pipe" };
        s.pipeThread.Start();
        s.sampleThread = new Thread(s.Sample) { IsBackground = true, Name = "Power sampler" };
        s.sampleThread.Start();
        return s;
    }

    // Firmware can reset the register on resume; write it again.
    internal void Reapply() { lock (gate) { if (stop.WaitOne(0)) return; CloseDriver(); Open(); } ApplyWanted(); }

    private string lastOpenError;

    private void Open()
    {
        if (stop.WaitOne(0)) return;   // never reopen the driver after Dispose
        if (driver != null) return;
        try
        {
            byte[] module = FindModule();
            if (module == null) throw new InvalidOperationException("The IntelMSR module is missing next to openbootcamp.exe.");
            var h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) throw new InvalidOperationException("PawnIO is not installed (set up fan control first). Error " + Marshal.GetLastWin32Error() + ".");
            uint r;
            if (!DeviceIoControl(h, LoadModule, module, (uint)module.Length, null, 0, out r, IntPtr.Zero))
            {
                int e = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new InvalidOperationException("PawnIO refused the IntelMSR module (" + e + ").");
            }
            driver = h;
            try
            {
                ulong units = ReadMsr(0x606);
                powerUnit = Math.Pow(2, -(int)(units & 0xF));
                energyUnit = Math.Pow(2, -(int)((units >> 8) & 0x1F));
                if (!haveOriginal) { original = ReadMsr(0x610); haveOriginal = true; }
                // The CPU's rated power, so limits are checked against the right range from the start.
                try
                {
                    double rated = (ReadMsr(0x614) & 0x7FFF) * powerUnit;
                    if (MacModels.FirmwareTdp <= 0 && rated > 0) MacModels.FirmwareTdp = rated;
                }
                catch (Exception) { }
            }
            catch (Exception)
            {
                driver = null;   // half-opened: try again next time instead of using unit 0
                powerUnit = 0;
                h.Dispose();
                throw;
            }
            error = null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            if (ex.Message != lastOpenError) TouchBarLog.Write("Power: " + ex.Message);   // once, not every 30 s
            lastOpenError = ex.Message;
        }
    }

    // Read and hashed once: Open retries every 30 s while PawnIO is missing.
    private static byte[] moduleCache;
    private static byte[] FindModule() { return moduleCache ?? (moduleCache = FindModule("IntelMSR.bin", ModuleHash)); }

    private static byte[] FindModule(string name, string hash)
    {
        foreach (string dir in new[] { AppDomain.CurrentDomain.BaseDirectory, Folder })
        {
            string path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            byte[] bytes = File.ReadAllBytes(path);
            using (var sha = SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") == hash) return bytes;
        }
        return null;
    }

    private void ApplyWanted()
    {
        lock (gate)
        {
            if (driver == null || wanted1 <= 0) return;
            if (checkSaved)
            {
                // The CPU's own rating sets the allowed range; until it is known, write nothing.
                if (MacModels.FirmwareTdp <= 0) return;
                checkSaved = false;
                FitSaved();
            }
            try { Write(wanted1, wanted2); }
            catch (Exception ex) { error = ex.Message; TouchBarLog.Write("Power: apply failed: " + ex.Message); }
        }
    }

    private void Write(double pl1, double pl2)
    {
        if (powerUnit <= 0) throw new InvalidOperationException("The CPU power unit could not be read.");
        ulong v = ReadMsr(0x610);
        if ((v >> 63) != 0) throw new FirmwareLockedException();
        ulong p1 = (ulong)Math.Round(pl1 / powerUnit) & 0x7FFF, p2 = (ulong)Math.Round(pl2 / powerUnit) & 0x7FFF;
        v = (v & ~0x7FFFUL) | p1 | (1UL << 15);
        v = (v & ~(0x7FFFUL << 32)) | (p2 << 32) | (1UL << 47);
        WriteMsr(0x610, v);
    }

    private void Restore()
    {
        if (driver != null && haveOriginal) WriteMsr(0x610, original);
    }

    private PowerState Snapshot()
    {
        var s = new PowerState { Error = error, Watts = watts };
        if (driver == null) return s;
        try
        {
            ulong v = ReadMsr(0x610);
            s.Pl1 = (v & 0x7FFF) * powerUnit;
            s.Pl2 = ((v >> 32) & 0x7FFF) * powerUnit;
            s.OriginalPl1 = (original & 0x7FFF) * powerUnit;
            // Apple firmware sets PL1 to 100 W, so presets for unlisted Macs use the CPU's rated power.
            try { s.RatedTdp = (ReadMsr(0x614) & 0x7FFF) * powerUnit; } catch (Exception) { }
            if (MacModels.FirmwareTdp <= 0 && s.RatedTdp > 0) MacModels.FirmwareTdp = s.RatedTdp;
            s.OriginalPl2 = ((original >> 32) & 0x7FFF) * powerUnit;
            s.Available = true;
        }
        catch (Exception ex) { s.Error = ex.Message; }
        return s;
    }

    private void Sample()
    {
        ulong last = 0; DateTime lastTime = DateTime.MinValue; int tick = 0;
        while (!stop.WaitOne(5000))
        {
            lock (gate)
            {
                if (driver == null) { if (++tick % 6 == 0) { Open(); } continue; }
                try
                {
                    ulong e = ReadMsr(0x611) & 0xFFFFFFFF;
                    DateTime now = DateTime.UtcNow;
                    if (lastTime != DateTime.MinValue)
                    {
                        ulong delta = e >= last ? e - last : e + 0x100000000UL - last;
                        double seconds = (now - lastTime).TotalSeconds;
                        if (seconds > 0.5) watts = delta * energyUnit / seconds;   // clock changes give nonsense
                    }
                    last = e; lastTime = now;
                    // Re-assert the wanted limits every 10 s in case firmware or another tool changed them.
                    if (checkSaved && tick % 2 == 0) ApplyWanted();   // the driver may have read the CPU's rating by now
                    if (++tick % 2 == 0 && wanted1 > 0 && !checkSaved)
                    {
                        PowerState s = Snapshot();
                        if (Math.Abs(s.Pl1 - wanted1) > 0.2 || Math.Abs(s.Pl2 - wanted2) > 0.2)
                        {
                            try { Write(wanted1, wanted2); }
                            catch (FirmwareLockedException) { wanted1 = wanted2 = 0; SaveSettings(); throw; }   // firmware lock: stop retrying every 10 s (other failures, like a stale handle after wake, keep retrying)
                        }
                    }
                    if (tick % 2 == 0) WatchFirmware();
                }
                catch (Exception ex) { error = ex.Message; }
            }
        }
    }

    private void Serve()
    {
        while (!stop.WaitOne(0))
        {
            try
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));
                // Up to 4 instances, and the next one is created as soon as a client connects: a silent
                // client can't block the pipe, and the name is never free for another process to take.
                var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 512, 512, security);
                try { pipe.WaitForConnection(); }
                catch (Exception) { pipe.Dispose(); throw; }
                System.Threading.ThreadPool.QueueUserWorkItem(delegate { Respond(pipe); });
            }
            catch (Exception ex)
            {
                TouchBarLog.Write("Power pipe: " + ex.Message);
                if (stop.WaitOne(1000)) return;
            }
        }
    }

    private void Respond(NamedPipeServerStream pipe)
    {
        try
        {
            using (pipe)
            {
                // One short line, read with a deadline: a client that connects and stays silent
                // (or streams endlessly) is dropped.
                string line = ReadLine(pipe, 128, 2000);
                if (line == null) return;
                byte[] reply = Encoding.ASCII.GetBytes(Handle(line) + "\r\n");
                // No drain wait: the short reply fits the pipe's buffer, and a client that never
                // reads would hold this instance forever.
                pipe.Write(reply, 0, reply.Length);
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Power pipe client: " + ex.Message); }
    }

    // Write to a temporary file, then swap it in: a crash or power loss never leaves a half-written file.
    internal static void WriteFileSafely(string path, string text)
    {
        string staging = path + ".tmp";
        File.WriteAllText(staging, text);
        if (File.Exists(path)) File.Replace(staging, path, null, true);
        else File.Move(staging, path);
    }

    private static string ReadLine(NamedPipeServerStream pipe, int max, int timeoutMs)
    {
        var buffer = new byte[max];
        int length = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (length < max)
        {
            int left = timeoutMs - (int)clock.ElapsedMilliseconds;
            if (left <= 0) return null;
            var read = pipe.ReadAsync(buffer, length, max - length);
            if (!read.Wait(left) || read.Result == 0) return null;
            int end = Array.IndexOf(buffer, (byte)10, length, read.Result);
            length += read.Result;
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end).TrimEnd((char)13);
        }
        return null;
    }

    private readonly object chargeGate = new object();

    private string Handle(string line)
    {
        string[] p = line.Trim().Split(' ');
        if (p[0] == "wifi")
        {
            try
            {
                if (p.Length == 2 && p[1] == "fix")
                {
                    WifiRecovery w = WifiRecovery.Current;
                    return w != null && w.FixNow() ? "wifi fixing" : "error No Wi-Fi adapter was found, or Wi-Fi is already being restarted.";
                }
                if (p.Length == 2) WifiRecovery.Enabled = p[1] == "on";
                return "wifi " + (WifiRecovery.Enabled ? "on" : "off");
            }
            catch (Exception ex) { return "error " + ex.Message.Replace('\n', ' '); }
        }
        if (stop.WaitOne(0)) return "error The service is stopping.";
        if (p[0] == "charge")
        {
            try
            {
                int v;
                lock (chargeGate) v = p.Length == 2 ? ChargeLimit.Write(Int32.Parse(p[1], CultureInfo.InvariantCulture)) : ChargeLimit.Read();
                return "charge " + v;
            }
            catch (Exception ex) { return "error " + ex.Message.Replace('\n', ' '); }
        }
        lock (gate)
        {
            if (stop.WaitOne(0)) return "error The service is stopping.";   // never reopen the driver after Dispose
            try
            {
                if (p[0] == "set" && p.Length == 3)
                {
                    double a = Parse(p[1]), b = Parse(p[2]);
                    if (!ValidLimits(a, b)) throw new ArgumentException("Limits out of range.");
                    if (driver == null) Open();
                    if (driver == null) throw new InvalidOperationException(error);
                    Write(a, b);
                    wanted1 = a; wanted2 = b; checkSaved = false;   // chosen now, within the range the UI shows
                    SaveSettings();
                }
                else if (p[0] == "firmware")
                    return String.Format(CultureInfo.InvariantCulture, "firmware {0:0.###} {1:0.###} {2}", firmwarePl1, firmwarePl2, prochotSeen ? 1 : 0);
                else if (p[0] == "reset")
                {
                    Restore();
                    wanted1 = wanted2 = 0; checkSaved = false;
                    SaveSettings();
                }
                PowerState s = Snapshot();
                return String.Format(CultureInfo.InvariantCulture, "ok {0} {1:0.###} {2:0.###} {3:0.###} {4:0.###} {5:0.###} {6:0.###} {7}",
                    s.Available ? 1 : 0, s.Pl1, s.Pl2, s.Watts, s.OriginalPl1, s.OriginalPl2, s.RatedTdp, (s.Error ?? "").Replace('\n', ' '));
            }
            catch (Exception ex) { return "error " + ex.Message.Replace('\n', ' '); }
        }
    }

    private static double Parse(string s) { return Double.Parse(s, CultureInfo.InvariantCulture); }

    // Rejects NaN/infinity too: NaN slips through plain comparisons and would write 0 W limits.
    private static bool ValidLimits(double a, double b)
    {
        return !Double.IsNaN(a) && !Double.IsNaN(b) && a >= PowerPresets.MinWatts && a <= PowerPresets.MaxSustained
            && b >= a && b <= PowerPresets.MaxWatts;
    }

    private void LoadSettings()
    {
        try
        {
            string[] p = File.ReadAllText(SettingsPath).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2) { wanted1 = Parse(p[0]); wanted2 = Parse(p[1]); }
            if (Double.IsNaN(wanted1) || Double.IsNaN(wanted2) || wanted1 <= 0) wanted1 = wanted2 = 0;
            else if (MacModels.FirmwareTdp <= 0) checkSaved = true;   // range unknown until the driver reads the CPU's rating
            else FitSaved();
        }
        catch (Exception) { }
    }

    // Saved by an older version, or on other hardware: keep it, pulled into this Mac's range.
    private void FitSaved()
    {
        if (ValidLimits(wanted1, wanted2)) return;
        wanted1 = Math.Max(PowerPresets.MinWatts, Math.Min(PowerPresets.MaxSustained, wanted1));
        wanted2 = Math.Max(wanted1, Math.Min(PowerPresets.MaxWatts, wanted2));
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            WriteFileSafely(SettingsPath, wanted1 > 0
                ? wanted1.ToString(CultureInfo.InvariantCulture) + " " + wanted2.ToString(CultureInfo.InvariantCulture) : "");
        }
        catch (Exception ex) { TouchBarLog.Write("Power: save failed: " + ex.Message); }
    }

    private void CloseDriver()
    {
        if (driver != null) { driver.Dispose(); driver = null; }
        if (mchbar != null) { mchbar.Dispose(); mchbar = null; }
        mchbarFailed = false;
        firmwarePl1 = firmwarePl2 = -1;   // no stale reading while the driver is closed
    }

    public void Dispose()
    {
        stop.Set();
        // Unblock WaitForConnection.
        try { using (var c = new NamedPipeClientStream(".", PipeName)) c.Connect(200); } catch (Exception) { }
        lock (gate) CloseDriver();
        if (sampleThread != null) sampleThread.Join(6000);
    }

    // ── ThrottleStop guard ──
    // The add-on may only change BD PROCHOT (MSR 0x1FC bit 0). These are the other CPU registers
    // ThrottleStop knows how to write (C1E and the rest of POWER_CTL, clock modulation, SpeedStep and
    // turbo, PP0/PP1 limits, current limit, uncore ratio, C-state limit, power-saving bias). 0x610 is
    // left out: openbootcamp's own power limits own it.
    private static readonly uint[] Guarded = { 0x1FC, 0x19A, 0x1A0, 0x1AA, 0x601, 0x620, 0x638, 0x640, 0xE2, 0x1B0 };
    private readonly Dictionary<uint, ulong> baseline = new Dictionary<uint, ulong>();

    private static ulong GuardMask(uint msr) { return msr == 0x1FC ? ~1UL : ~0UL; }

    // Records the registers while ThrottleStop isn't running.
    internal void CaptureBaseline()
    {
        lock (gate)
        {
            Open();
            if (driver == null) return;
            baseline.Clear();
            foreach (uint msr in Guarded)
                try { baseline[msr] = ReadMsr(msr); } catch (Exception) { }   // not on every CPU
            TouchBarLog.Write("ThrottleStop guard: watching " + baseline.Count + " CPU registers.");
        }
    }

    internal bool HasBaseline { get { lock (gate) return baseline.Count > 0; } }

    // Registers that differ from the baseline (other than BD PROCHOT). With restore, writes the
    // baseline back (a register firmware locked stays as it is).
    internal List<string> CheckBaseline(bool restore)
    {
        var changed = new List<string>();
        lock (gate)
        {
            Open();
            if (driver == null) return changed;
            foreach (KeyValuePair<uint, ulong> b in baseline)
            {
                ulong now;
                try { now = ReadMsr(b.Key); } catch (Exception) { continue; }
                ulong mask = GuardMask(b.Key);
                if ((now & mask) == (b.Value & mask)) continue;
                string what = "0x" + b.Key.ToString("X") + ": 0x" + b.Value.ToString("X") + " -> 0x" + now.ToString("X");
                if (restore)
                    try { WriteMsr(b.Key, (b.Value & mask) | (now & ~mask)); what += " (restored)"; }
                    catch (Exception) { what += " (could not restore)"; }
                changed.Add(what);
            }
        }
        return changed;
    }

    private ulong ReadMsr(uint msr) { return Call("ioctl_read_msr", new ulong[] { msr }, 1)[0]; }
    private void WriteMsr(uint msr, ulong value) { Call("ioctl_write_msr", new ulong[] { msr, value }, 0); }

    // Reads the firmware's memory-mapped limit and the external-throttle (PROCHOT) flags. Read-only.
    private void WatchFirmware()
    {
        try
        {
            ulong reasons = ReadMsr(0x64F), pkg = ReadMsr(0x1B1);
            // 0x64F bit 0 / 16: PROCHOT status / log; 0x1B1 bit 2 / 3: package PROCHOT# event / log.
            bool prochot = (reasons & 0x10001UL) != 0 || (pkg & 0xCUL) != 0;
            if (prochot && !prochotSeen) TouchBarLog.Write("Power: BD PROCHOT throttling seen (0x64F=0x" + reasons.ToString("X") + ", 0x1B1=0x" + pkg.ToString("X") + ").");
            prochotSeen |= prochot;
        }
        catch (Exception) { }
        if (mchbar == null && !mchbarFailed)
        {
            byte[] module = FindModule("IntelMCHBAR.bin", MchbarHash);
            var h = module == null ? null : CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            uint r;
            if (h != null && !h.IsInvalid && DeviceIoControl(h, LoadModule, module, (uint)module.Length, null, 0, out r, IntPtr.Zero)) mchbar = h;
            else { if (h != null) h.Dispose(); mchbarFailed = true; return; }
        }
        if (mchbar == null) return;
        try
        {
            ulong v = Call(mchbar, "ioctl_read_qword", new ulong[] { 0x59A0 }, 1)[0];
            firmwarePl1 = ((v >> 15) & 1) != 0 ? (v & 0x7FFF) * powerUnit : -1;
            firmwarePl2 = ((v >> 47) & 1) != 0 ? ((v >> 32) & 0x7FFF) * powerUnit : -1;
            bool below = wanted1 > 0 && ((firmwarePl1 > 0 && firmwarePl1 < wanted1 - 0.5) || (firmwarePl2 > 0 && firmwarePl2 < wanted2 - 0.5));
            if (below && !firmwareBelowLogged) TouchBarLog.Write("Power: the firmware limit (" + firmwarePl1 + " / " + firmwarePl2 + " W) is below ours.");
            firmwareBelowLogged = below;
        }
        catch (Exception) { firmwarePl1 = firmwarePl2 = -1; }
    }

    private ulong[] Call(string function, ulong[] args, int outputs) { return Call(driver, function, args, outputs); }

    private static ulong[] Call(SafeFileHandle handle, string function, ulong[] args, int outputs)
    {
        var input = new byte[32 + 8 * args.Length];
        Encoding.ASCII.GetBytes(function).CopyTo(input, 0);
        for (int i = 0; i < args.Length; i++) BitConverter.GetBytes(args[i]).CopyTo(input, 32 + 8 * i);
        var output = new byte[8 * Math.Max(1, outputs)];
        uint returned;
        if (!DeviceIoControl(handle, Execute, input, (uint)input.Length, output, (uint)output.Length, out returned, IntPtr.Zero))
            throw new InvalidOperationException(function + " failed (" + Marshal.GetLastWin32Error() + ").");
        var values = new ulong[outputs];
        for (int i = 0; i < outputs; i++) values[i] = BitConverter.ToUInt64(output, 8 * i);
        return values;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}

// ───────────────────────── App side ─────────────────────────

internal static class PowerClient
{
    internal static PowerState Get() { return Send("get"); }
    internal static PowerState Set(double pl1, double pl2)
    {
        return Send(String.Format(CultureInfo.InvariantCulture, "set {0} {1}", pl1, pl2));
    }
    internal static PowerState Reset() { return Send("reset"); }

    // Returns the SMC charge limit in percent, or throws with the service's message.
    internal static int Charge(int set)
    {
        string reply = Raw(set > 0 ? "charge " + set : "charge");
        if (reply.StartsWith("charge ", StringComparison.Ordinal)) return Int32.Parse(reply.Substring(7), CultureInfo.InvariantCulture);
        throw new InvalidOperationException(reply.StartsWith("error ", StringComparison.Ordinal) ? reply.Substring(6) : reply);
    }

    // Automatic Wi-Fi recovery switch (kept by the service). null = service unavailable.
    // The firmware's own power limit (-1 = unknown) and whether BD PROCHOT has throttled the CPU. Null: no answer.
    internal static double[] Firmware()
    {
        try
        {
            string[] p = Raw("firmware").Split(' ');
            if (p.Length == 4 && p[0] == "firmware")
                return new[] { Double.Parse(p[1], CultureInfo.InvariantCulture), Double.Parse(p[2], CultureInfo.InvariantCulture), Double.Parse(p[3], CultureInfo.InvariantCulture) };
        }
        catch (Exception) { }
        return null;
    }

    // Asks the service to restart the Wi-Fi adapter now. Null when it started; otherwise why not.
    internal static string FixWifi()
    {
        try
        {
            string reply = Raw("wifi fix");
            if (reply == "wifi fixing") return null;
            return reply != null && reply.StartsWith("error ") ? reply.Substring(6) : "The openbootcamp service didn't answer.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    internal static bool? WifiRecovery(bool? set)
    {
        try
        {
            string reply = Raw(set.HasValue ? (set.Value ? "wifi on" : "wifi off") : "wifi");
            if (reply == "wifi on") return true;
            if (reply == "wifi off") return false;
        }
        catch (Exception) { }
        return null;
    }

    // Older services send no rated-power field.
    private static double Rated(string[] p)
    {
        double v;
        return p.Length > 7 && Double.TryParse(p[7], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
    }

    private static string Raw(string command)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", PowerLimitsService.PipeName, PipeDirection.InOut))
            {
                pipe.Connect(1500);
                var writer = new StreamWriter(pipe, Encoding.ASCII) { AutoFlush = true };
                writer.WriteLine(command);
                var reader = new StreamReader(pipe, Encoding.ASCII);
                var line = System.Threading.Tasks.Task.Run(() => reader.ReadLine());
                if (!line.Wait(15000)) return "error The openbootcamp service did not answer.";
                return line.Result ?? "error No reply from the openbootcamp service.";
            }
        }
        catch (TimeoutException) { return "error The openbootcamp service is not running."; }
        catch (IOException ex) { return "error Lost the connection to the openbootcamp service: " + ex.Message; }
        catch (AggregateException ex) { return "error Lost the connection to the openbootcamp service: " + (ex.InnerException ?? ex).Message; }
        catch (Exception ex) { return "error Couldn't talk to the openbootcamp service: " + ex.Message; }
    }

    private static PowerState Send(string command)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", PowerLimitsService.PipeName, PipeDirection.InOut))
            {
                pipe.Connect(1500);
                var writer = new StreamWriter(pipe, Encoding.ASCII) { AutoFlush = true };
                var reader = new StreamReader(pipe, Encoding.ASCII);
                writer.WriteLine(command);
                var read = System.Threading.Tasks.Task.Run(() => reader.ReadLine());
                if (!read.Wait(15000)) return new PowerState { Error = "The openbootcamp service did not answer." };
                string reply = read.Result ?? "error No reply from the openbootcamp service.";
                if (reply.StartsWith("error ", StringComparison.Ordinal))
                    return new PowerState { Error = reply.Substring(6) };
                string[] p = reply.Split(new[] { ' ' }, 9);
                Func<int, double> d = i => Double.Parse(p[i], CultureInfo.InvariantCulture);
                return new PowerState
                {
                    Available = p[1] == "1", Pl1 = d(2), Pl2 = d(3), Watts = d(4), OriginalPl1 = d(5), OriginalPl2 = d(6), RatedTdp = Rated(p),
                    Error = p.Length > 8 && p[8].Length > 0 ? p[8] : null
                };
            }
        }
        catch (TimeoutException) { return new PowerState { Error = "The openbootcamp service is not running." }; }
        catch (Exception ex) { return new PowerState { Error = ex.Message }; }
    }
}

internal sealed class FirmwareLockedException : InvalidOperationException
{
    internal FirmwareLockedException() : base("The firmware locked the power limits.") { }
}
