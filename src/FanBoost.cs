using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Fan control for every Intel Mac the Apple SMC driver supports, with 1 to 4 fans:
//  - T2 Macs (2018+): per-fan mode keys FnMd (0 auto / 1 manual), float targets FnTg.
//  - Older Macs: a force bitmask "FS! " (bit n = fan n manual), fpe2 targets FnTg.
// Every fan touched is put back in automatic mode, and that is verified, however control ends.
internal static partial class CoolingHardware
{
    internal const int BoostSeconds = 8;
    internal const int CurveCutoff = 95;
    internal const int MaxFans = 4;
    internal static readonly int[] CurveTemperatures = { 35, 45, 55, 65, 75, 85, 90, CurveCutoff };
    private const string SmcMutexName = @"Global\AppleSmcAccess";

    // Fans this Mac reported last time it was read (the UI shows one curve per fan). 0 = unknown.
    internal static volatile int KnownFans;

    internal static string ControlFans(CancellationToken stop, Action<string> progress, int[][] curves)
    {
        return WithSmcSession(handle => ControlWithRecovery(handle, stop, progress, curves));
    }

    // Called by the service at start and after wake: fans left in manual mode with nothing driving
    // them (the app and its fan worker were killed, or crashed with the Mac) go back to Apple's
    // automatic control. Nothing is touched while any fan control holds the SMC lock or another
    // fan utility runs. Returns what it did, or null when there was nothing to do.
    internal static string RestoreAbandonedFans()
    {
        if (!MacModels.IsMac()) return null;
        foreach (string utility in new[] { "MacsFanControl", "smcFanControl" })
        {
            var running = System.Diagnostics.Process.GetProcessesByName(utility);
            foreach (var p in running) p.Dispose();
            if (running.Length > 0) return null;
        }
        using (Mutex gate = SharedMutex())
        {
            bool held;
            try { held = gate.WaitOne(0); }
            catch (AbandonedMutexException) { held = true; }   // its owner died: exactly the case to fix
            if (!held) return null;                             // openbootcamp's fan control is running
            try
            {
                using (var handle = OpenCoolingSession())
                {
                    int count = FanCount(handle);
                    bool forceBits = UsesForceBits(handle);
                    var fixedFans = new List<string>();
                    for (int fan = 0; fan < count; fan++)
                        if (ModeOf(handle, fan, forceBits) != 0)
                        {
                            string error = RestoreFanAuto(handle, fan);
                            fixedFans.Add("fan " + (fan + 1) + (error == null ? " restored" : ": " + error));
                        }
                    return fixedFans.Count == 0 ? null : "Fans left in manual mode: " + String.Join(", ", fixedFans) + ".";
                }
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    // Puts every fan back in Apple automatic mode; used when the fan worker died mid-run.
    // wait: how long to wait for the SMC lock (at shutdown the fan worker is still letting go of it).
    internal static string RestoreAutomaticFans(int wait = 1800)
    {
        return WithSmcSession(wait, handle =>
        {
            var failures = new List<string>();
            for (int fan = 0; fan < FanCount(handle); fan++)
            {
                string error = RestoreFanAuto(handle, fan);
                if (error != null) failures.Add("Fan " + (fan + 1) + ": " + error);
            }
            return failures.Count == 0 ? null : String.Join(" ", failures);
        });
    }

    internal static int ReadChargeCeiling()
    {
        return WithSmcSession(handle =>
        {
            RequireFormat(handle, "BCLM", 1, "ui8");
            int ceiling = (int)ReadNumber(handle, "BCLM");
            if (ceiling < 50 || ceiling > 100)
                throw new InvalidOperationException("The SMC returned a charge limit outside the supported 50–100% range.");
            return ceiling;
        });
    }

    private static T WithSmcSession<T>(Func<Smc, T> operation) { return WithSmcSession(1800, operation); }

    private static T WithSmcSession<T>(int wait, Func<Smc, T> operation)
    {
        if (!MacModels.IsMac())
            throw new InvalidOperationException("Fan control needs a Mac with Apple's System Management Controller.");
        Mutex gate;
        try { gate = SharedMutex(); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Another signed-in user is controlling the fans. Try again when they are done."); }
        using (gate)
        {
            bool held;
            try { held = gate.WaitOne(wait); }
            catch (AbandonedMutexException) { held = true; }
            if (!held)
                throw new InvalidOperationException("The Apple SMC is busy. Exit other fan utilities and retry.");
            try
            {
                using (var handle = OpenCoolingSession())
                    return operation(handle);
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    // One SMC lock for every signed-in user (a default-DACL mutex would lock the second user out).
    internal static Mutex SharedMutex()
    {
        var security = new System.Security.AccessControl.MutexSecurity();
        security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null),
            System.Security.AccessControl.MutexRights.Synchronize | System.Security.AccessControl.MutexRights.Modify,
            System.Security.AccessControl.AccessControlType.Allow));
        bool created;
        return new Mutex(false, SmcMutexName, out created, security);
    }

    internal static int FanCount(Smc handle)
    {
        int count = (int)ReadNumber(handle, "FNum");
        if (count < 1 || count > MaxFans)
            throw new InvalidOperationException(count == 0 ? "This Mac has no fans to control." : "The SMC reported " + count + " fans.");
        KnownFans = count;
        return count;
    }

    private static bool KeyExists(Smc handle, string key)
    {
        try { ReadKey(handle, 0x13, key, 6); return true; }
        catch (Exception) { return false; }
    }

    // Older Macs have no FnMd keys; manual mode is a bit per fan in "FS! ".
    private static bool UsesForceBits(Smc handle)
    {
        return !KeyExists(handle, "F0Md") && KeyExists(handle, "FS! ");
    }

    private static double ModeOf(Smc handle, int fan, bool forceBits)
    {
        if (!forceBits) return ReadNumber(handle, "F" + fan + "Md");
        return ((int)ReadNumber(handle, "FS! ") >> fan) & 1;
    }

    private static void SetManual(Smc handle, int fan, bool manual, bool forceBits)
    {
        if (!forceBits) { WriteFanKey(handle, "F" + fan + "Md", new byte[] { (byte)(manual ? 1 : 0) }); return; }
        int bits = (int)ReadNumber(handle, "FS! ");
        bits = manual ? bits | (1 << fan) : bits & ~(1 << fan);
        WriteFanKey(handle, "FS! ", new[] { (byte)(bits >> 8), (byte)bits });
    }

    // A target in the key's own format: float (T2) or fpe2 (older Macs, big-endian RPM × 4).
    private static byte[] EncodeTarget(Smc handle, string key, float rpm)
    {
        byte[] info = ReadKey(handle, 0x13, key, 6);
        string type = Encoding.ASCII.GetString(info, 1, 4).TrimEnd(' ', '\0');
        if (type == "flt" && info[0] == 4) return BitConverter.GetBytes(rpm);
        if (type == "fpe2" && info[0] == 2)
        {
            int raw = (int)Math.Round(rpm * 4);
            return new[] { (byte)(raw >> 8), (byte)raw };
        }
        throw new InvalidOperationException(key + " has an unsupported SMC format.");
    }

    private static string ControlWithRecovery(Smc handle, CancellationToken stop, Action<string> progress, int[][] curves)
    {
        int count = FanCount(handle);
        bool forceBits = UsesForceBits(handle);
        var targets = new float[count];
        var minimums = new double[count];
        var maximums = new double[count];
        var automaticTargets = new double[count];
        for (int fan = 0; fan < count; fan++)
        {
            string key = "F" + fan;
            if (!forceBits) RequireFormat(handle, key + "Md", 1, "ui8", "flag");
            RequireFormat(handle, key + "Tg", -1, "flt", "fpe2");
            if (ModeOf(handle, fan, forceBits) != 0)
            {
                // Left manual by a crashed run or a closed utility: hand it back unless something still drives it.
                if (IsRunning("MacsFanControl") || IsRunning("smcFanControl"))
                    throw new InvalidOperationException("Another fan utility controls the fans. Close it and retry.");
                RestoreFanAuto(handle, fan);
                if (ModeOf(handle, fan, forceBits) != 0)
                    throw new InvalidOperationException("Fan " + (fan + 1) + " is stuck in manual mode. Restart the Mac and retry.");
            }
            double minimum = ReadSpeed(handle, key + "Mn");
            double maximum = ReadSpeed(handle, key + "Mx");
            if (minimum <= 0 || minimum >= maximum)
                throw new InvalidOperationException("The SMC returned inconsistent limits for fan " + (fan + 1) + ".");
            minimums[fan] = minimum;
            maximums[fan] = maximum;
            automaticTargets[fan] = Math.Min(maximum, ReadSpeed(handle, key + "Tg"));
            targets[fan] = (float)maximum;
        }

        // Max: hold every fan at its maximum until stopped (a flat 100 % curve, same safety checks).
        bool max = curves == null;
        if (max)
        {
            curves = new int[count][];
            for (int fan = 0; fan < count; fan++) { curves[fan] = new int[CurveTemperatures.Length]; for (int i = 0; i < curves[fan].Length; i++) curves[fan][i] = 100; }
        }
        Func<int, int[]> curveFor = fan => curves[Math.Min(fan, curves.Length - 1)];   // extra fans follow the last curve
        // At or above the cutoff, or with no readable sensor, a fan runs at its maximum (never back to automatic).
        Func<int, double?, float> targetFor = (fan, t) => max || !t.HasValue || t.Value >= CurveCutoff
            ? (float)maximums[fan] : CurveTarget(curveFor(fan), t.Value, minimums[fan], maximums[fan], automaticTargets[fan]);
        if (curves != null)
        {
            ValidateCurves(curves);
            double? temperature = GetCurveTemperature(handle);
            if (!temperature.HasValue && !max)
                throw new IOException("No CPU temperature sensor reported a usable value, so a curve can't be followed. Max still works.");
            for (int fan = 0; fan < count; fan++)
                targets[fan] = targetFor(fan, temperature);
        }

        int touched = 0;
        var lowReadings = new int[count];   // a stopped fan needs a few seconds to spin up
        var started = System.Diagnostics.Stopwatch.StartNew();
        Exception failure = null;
        var restoreFailures = new List<string>();
        try
        {
            for (int fan = 0; fan < count; fan++)
            {
                stop.ThrowIfCancellationRequested();
                string key = "F" + fan;
                touched = fan + 1;
                SetManual(handle, fan, true, forceBits);
                WriteFanKey(handle, key + "Tg", EncodeTarget(handle, key + "Tg", targets[fan]));
                WaitForFanTarget(handle, fan, forceBits, targets[fan], stop);
            }
            progress("Targets confirmed: " + Rpm(targets) + ".");
            while (PauseAndWait(handle, stop))
                {
                    double? temperature = GetCurveTemperature(handle);
                    var actual = new double[count];
                    for (int fan = 0; fan < count; fan++)
                    {
                        string key = "F" + fan;
                        if (ModeOf(handle, fan, forceBits) != 1)
                            throw new IOException("The SMC exited manual mode for fan " + (fan + 1) + ".");
                        actual[fan] = ReadSpeed(handle, key + "Ac");
                        lowReadings[fan] = actual[fan] < minimums[fan] / 2 ? lowReadings[fan] + 1 : 0;
                        if (started.Elapsed.TotalSeconds > 15 && lowReadings[fan] >= 3)
                            throw new IOException("Fan " + (fan + 1) + " fell below half its minimum RPM.");
                        float target = targetFor(fan, temperature);
                        if (Math.Abs(ReadSpeed(handle, key + "Tg") - target) > 1)
                        {
                            stop.ThrowIfCancellationRequested();
                            WriteFanKey(handle, key + "Tg", EncodeTarget(handle, key + "Tg", target));
                            WaitForFanTarget(handle, fan, forceBits, target, stop);
                        }
                        targets[fan] = target;
                    }
                    // Machine-readable reading first, so the window's RPM and temperature stay live.
                    progress(ReadingTag + (temperature ?? Double.NaN).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " "
                        + String.Join(" ", actual.Select(v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture))));
                    progress((temperature.HasValue ? "CPU " + Units.Format(temperature.Value, "N1") + " · " : "") +(count == 1 ? "Fan " : "Fans ") + Rpm(actual) + "."
                        + Environment.NewLine + (max ? "Max speed" : "Curve target" + (count == 1 ? " " : "s ")) + (max ? "" : Rpm(targets)) + (max ? " until you switch modes." : "."));
                }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            if (touched > 0)
                try { ResumePatiently(handle, 15000); } catch (Exception) { }   // closed if a pause was cut short
            for (int fan = 0; fan < touched; fan++)
            {
                string error = RestoreFanAuto(handle, fan);
                if (error != null)
                    restoreFailures.Add("Fan " + (fan + 1) + ": " + error);
            }
        }
        if (restoreFailures.Count != 0)
            throw new IOException("Automatic mode could not be verified. " + String.Join(" ", restoreFailures), failure);
        if (failure != null)
            throw new IOException("Manual control stopped. Automatic mode verified for the fans touched. " + failure.Message, failure);
        return touched == 0 ? "Manual control canceled." : "Apple automatic fan control restored.";
    }

    // Progress line carrying "temperature rpm1 rpm2 …" (invariant culture) for the UI, not for display.
    internal const string ReadingTag = "reading:";

    internal static CoolingReading ParseReading(string message)
    {
        string[] p = message.Substring(ReadingTag.Length).Split(' ');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var speeds = new double[p.Length - 1];
        for (int i = 1; i < p.Length; i++) speeds[i - 1] = Double.Parse(p[i], inv);
        double t = Double.Parse(p[0], inv);
        return new CoolingReading(speeds, Double.IsNaN(t) ? (double?)null : t, "CPU");
    }

    // Waits 2 s with the SMC handle closed; false when control was cancelled.
    private static bool PauseAndWait(Smc handle, System.Threading.CancellationToken stop)
    {
        handle.Pause();
        bool cancelled = stop.WaitHandle.WaitOne(2000);
        ResumePatiently(handle, 10000);
        return !cancelled;
    }

    private static bool IsRunning(string name)
    {
        System.Diagnostics.Process[] found = System.Diagnostics.Process.GetProcessesByName(name);
        foreach (System.Diagnostics.Process p in found) p.Dispose();
        return found.Length > 0;
    }

    // Another user of the driver (Macs Fan Control, a charge-limit write) may hold it for a while.
    private static void ResumePatiently(Smc handle, int milliseconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { handle.Resume(); return; }
            catch (IOException) { if (clock.ElapsedMilliseconds > milliseconds) throw; Thread.Sleep(50); }
        }
    }

    private static string Rpm<T>(T[] values) where T : IConvertible
    {
        return String.Join(" / ", values.Select(v => Convert.ToDouble(v).ToString("N0"))) + " RPM";
    }

    internal static void ValidateCurves(int[][] curves)
    {
        if (curves == null || curves.Length < 1 || curves.Length > MaxFans)
            throw new ArgumentException("One curve per fan is required.");
        foreach (int[] curve in curves)
        {
            if (curve == null || curve.Length != CurveTemperatures.Length)
                throw new ArgumentException("Each fan needs eight curve points.");
            int previous = 0;
            foreach (int percent in curve)
            {
                if (percent < previous || percent > 100)
                    throw new ArgumentException("Fan curves must stay between 0% and 100% and rise or stay level.");
                previous = percent;
            }
        }
    }

    // CPU temperature sensors, most direct first; models differ in which ones they have.
    internal static readonly string[] CpuSensors = { "TCXC", "TC0P", "TC0D", "TC0E", "TC0F", "TC0H", "TCAD", "TC1C", "TC2C", "TC0C" };

    private static double? GetCurveTemperature(Smc handle)
    {
        foreach (string key in CpuSensors)
        {
            double? temperature = ReadTemperature(handle, key);
            if (temperature.HasValue) return temperature.Value;
        }
        return null;
    }

    internal static float CurveTarget(int[] curve, double temperature, double minimum, double maximum, double automaticTarget)
    {
        double percent = curve[0];
        if (temperature >= CurveTemperatures[CurveTemperatures.Length - 1])
            percent = curve[curve.Length - 1];
        else
            for (int i = 1; i < CurveTemperatures.Length; i++)
            {
                if (temperature <= CurveTemperatures[i - 1])
                    break;
                if (temperature <= CurveTemperatures[i])
                {
                    double fraction = (temperature - CurveTemperatures[i - 1])
                        / (CurveTemperatures[i] - CurveTemperatures[i - 1]);
                    percent = curve[i - 1] + (curve[i] - curve[i - 1]) * fraction;
                    break;
                }
            }
        // The fan's own minimum is the floor. (The automatic target read when the curve started is a
        // snapshot: if the CPU was hot then, it kept the fans loud for the whole session.)
        return (float)Math.Min(maximum, Math.Max(minimum, minimum + (maximum - minimum) * percent / 100.0));
    }

    private static void WaitForFanTarget(Smc handle, int fan, bool forceBits, float requested, CancellationToken stop)
    {
        string key = "F" + fan;
        double mode = -1;
        double target = -1;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            stop.ThrowIfCancellationRequested();
            mode = ModeOf(handle, fan, forceBits);
            target = ReadSpeed(handle, key + "Tg");
            if (mode == 1 && Math.Abs(target - requested) <= 1)
                return;
            stop.WaitHandle.WaitOne(75);
        }
        throw new IOException("Fan " + (fan + 1) + " reported mode " + mode + " and target " + target.ToString("N0")
            + " RPM after requesting " + requested.ToString("N0") + " RPM in manual mode.");
    }

    // length -1: any length.
    private static void RequireFormat(Smc handle, string key, int length, params string[] formats)
    {
        byte[] info = ReadKey(handle, 0x13, key, 6);
        string type = Encoding.ASCII.GetString(info, 1, 4).TrimEnd(' ', '\0');
        if ((length >= 0 && info[0] != length) || Array.IndexOf(formats, type) < 0)
            throw new InvalidOperationException(key + " has an unsupported SMC format.");
    }

    private static string RestoreFanAuto(Smc handle, int fan)
    {
        string lastError = null;
        bool forceBits;
        try { forceBits = UsesForceBits(handle); }
        catch (Exception ex) { return ex.Message; }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (ModeOf(handle, fan, forceBits) == 0)
                    return null;
            }
            catch (Exception ex) { lastError = ex.Message; }

            try
            {
                SetManual(handle, fan, false, forceBits);
                if (ModeOf(handle, fan, forceBits) == 0)
                    return null;
                lastError = "SMC still reports manual mode.";
            }
            catch (Exception ex) { lastError = ex.Message; }
            Thread.Sleep(150);
        }
        return lastError;
    }

    // Only fan mode and target keys may ever be written.
    private static void WriteFanKey(Smc smc, string key, byte[] value)
    {
        bool allowed = (Regex.IsMatch(key, "^F[0-3]Md$") && value.Length == 1 && value[0] <= 1)
            || (Regex.IsMatch(key, "^F[0-3]Tg$") && (value.Length == 4 || value.Length == 2))
            || (key == "FS! " && value.Length == 2 && value[0] == 0 && value[1] < 16);
        if (!allowed)
            throw new ArgumentException("Unsupported fan write.", "key");
        if (smc.Mfc) { MfcSmc.Write(smc.Handle, key, value); return; }
        SafeFileHandle handle = smc.Handle;

        const int nameLength = 32;
        var input = new byte[nameLength + 34 * sizeof(long)];
        Encoding.ASCII.GetBytes("ioctl_smc_write").CopyTo(input, 0);
        var cells = new long[34];
        cells[0] = BitConverter.ToUInt32(Encoding.ASCII.GetBytes(key), 0);
        cells[1] = value.Length;
        for (int i = 0; i < value.Length; i++)
            cells[2 + i] = value[i];
        Buffer.BlockCopy(cells, 0, input, nameLength, cells.Length * sizeof(long));
        uint returned;
        if (!DeviceIoControl(handle, ExecuteFunction, input, (uint)input.Length, null, 0, out returned, IntPtr.Zero))
            throw DriverError("Write SMC key " + key, Marshal.GetLastWin32Error());
    }
}
