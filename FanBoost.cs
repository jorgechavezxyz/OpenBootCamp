using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static partial class CoolingHardware
{
    internal const int BoostSeconds = 8;
    internal const int CurveCutoff = 95;
    internal static readonly int[] CurveTemperatures = { 35, 45, 55, 65, 75, 85, 90, CurveCutoff };
    private const string SmcMutexName = @"Global\AppleSmcAccess";

    internal static string ControlFans(CancellationToken stop, Action<string> progress, int[][] curves)
    {
        return WithSmcSession(handle => ControlWithRecovery(handle, stop, progress, curves));
    }

    // Puts both fans back in Apple automatic mode; used when the fan worker died mid-run.
    internal static string RestoreAutomaticFans()
    {
        return WithSmcSession(handle =>
        {
            var failures = new List<string>();
            for (int fan = 0; fan < 2; fan++)
            {
                string error = RestoreFanAuto(handle, "F" + fan + "Md");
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

    private static T WithSmcSession<T>(Func<Smc, T> operation)
    {
        using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
        {
            if (bios == null || !String.Equals(bios.GetValue("SystemManufacturer") as string, "Apple Inc.", StringComparison.OrdinalIgnoreCase)
                || !String.Equals(bios.GetValue("SystemProductName") as string, "MacBookPro15,2", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This SMC feature is available on the reference MacBookPro15,2 only.");
        }

        using (var gate = new Mutex(false, SmcMutexName))
        {
            bool held;
            try { held = gate.WaitOne(1800); }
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

    private static string ControlWithRecovery(Smc handle, CancellationToken stop, Action<string> progress, int[][] curves)
    {
        if (ReadNumber(handle, "FNum") != 2)
            throw new InvalidOperationException("The SMC did not report the two expected fans.");

        var targets = new float[2];
        var minimums = new double[2];
        var maximums = new double[2];
        var automaticTargets = new double[2];
        for (int fan = 0; fan < targets.Length; fan++)
        {
            string key = "F" + fan;
            RequireFormat(handle, key + "Md", 1, "ui8", "flag");
            RequireFormat(handle, key + "Tg", 4, "flt");
            if (ReadNumber(handle, key + "Md") != 0)
                throw new InvalidOperationException("Both fans must start in automatic mode.");
            double minimum = ReadSpeed(handle, key + "Mn");
            double maximum = ReadSpeed(handle, key + "Mx");
            if (minimum <= 0 || minimum >= maximum)
                throw new InvalidOperationException("The SMC returned inconsistent limits for fan " + (fan + 1) + ".");
            minimums[fan] = minimum;
            maximums[fan] = maximum;
            automaticTargets[fan] = Math.Min(maximum, ReadSpeed(handle, key + "Tg"));
            targets[fan] = (float)maximum;
        }

        if (curves != null)
        {
            ValidateCurves(curves);
            double temperature = GetCurveTemperature(handle);
            for (int fan = 0; fan < targets.Length; fan++)
                targets[fan] = CurveTarget(curves[fan], temperature, minimums[fan], maximums[fan], automaticTargets[fan]);
        }

        int touched = 0;
        Exception failure = null;
        var restoreFailures = new List<string>();
        try
        {
            for (int fan = 0; fan < targets.Length; fan++)
            {
                stop.ThrowIfCancellationRequested();
                string key = "F" + fan;
                touched = fan + 1;
                WriteFanKey(handle, key + "Md", new byte[] { 1 });
                WriteFanKey(handle, key + "Tg", BitConverter.GetBytes(targets[fan]));
                WaitForFanTarget(handle, key, targets[fan], stop);
            }
            progress("Targets confirmed: " + targets[0].ToString("N0") + " / " + targets[1].ToString("N0") + " RPM.");
            if (curves == null)
                stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(BoostSeconds));
            else
                while (!stop.WaitHandle.WaitOne(2000))
                {
                    double temperature = GetCurveTemperature(handle);
                    var actual = new double[targets.Length];
                    for (int fan = 0; fan < targets.Length; fan++)
                    {
                        string key = "F" + fan;
                        if (ReadNumber(handle, key + "Md") != 1)
                            throw new IOException("The SMC exited manual mode for fan " + (fan + 1) + ".");
                        actual[fan] = ReadSpeed(handle, key + "Ac");
                        if (actual[fan] < minimums[fan] / 2)
                            throw new IOException("Fan " + (fan + 1) + " fell below half its minimum RPM.");
                        float target = CurveTarget(curves[fan], temperature, minimums[fan], maximums[fan], automaticTargets[fan]);
                        if (Math.Abs(ReadSpeed(handle, key + "Tg") - target) > 1)
                        {
                            stop.ThrowIfCancellationRequested();
                            WriteFanKey(handle, key + "Tg", BitConverter.GetBytes(target));
                            WaitForFanTarget(handle, key, target, stop);
                        }
                        targets[fan] = target;
                    }
                    progress("CPU " + temperature.ToString("N1") + " °C · Fans "
                        + actual[0].ToString("N0") + " / " + actual[1].ToString("N0") + " RPM."
                        + Environment.NewLine + "Curve targets " + targets[0].ToString("N0") + " / " + targets[1].ToString("N0") + " RPM.");
                }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            for (int fan = 0; fan < touched; fan++)
            {
                string mode = "F" + fan + "Md";
                string error = RestoreFanAuto(handle, mode);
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

    internal static void ValidateCurves(int[][] curves)
    {
        if (curves == null || curves.Length != 2)
            throw new ArgumentException("Two fan curves are required.");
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

    private static double GetCurveTemperature(Smc handle)
    {
        double? temperature = ReadTemperature(handle, "TCXC");
        if (!temperature.HasValue)
            throw new IOException("The CPU PECI sensor did not report a usable temperature.");
        if (temperature.Value >= CurveCutoff)
            throw new IOException("CPU temperature reached the " + CurveCutoff + " °C cutoff.");
        return temperature.Value;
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
        return (float)Math.Min(maximum, Math.Max(automaticTarget, minimum + (maximum - minimum) * percent / 100.0));
    }

    private static void WaitForFanTarget(Smc handle, string key, float requested, CancellationToken stop)
    {
        double mode = -1;
        double target = -1;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            stop.ThrowIfCancellationRequested();
            mode = ReadNumber(handle, key + "Md");
            target = ReadSpeed(handle, key + "Tg");
            if (mode == 1 && Math.Abs(target - requested) <= 1)
                return;
            stop.WaitHandle.WaitOne(75);
        }
        throw new IOException(key + " reported mode " + mode + " and target " + target.ToString("N0")
            + " RPM after requesting " + requested.ToString("N0") + " RPM in manual mode.");
    }

    private static void RequireFormat(Smc handle, string key, int length, params string[] formats)
    {
        byte[] info = ReadKey(handle, 0x13, key, 6);
        string type = Encoding.ASCII.GetString(info, 1, 4).TrimEnd(' ', '\0');
        if (info[0] != length || Array.IndexOf(formats, type) < 0)
            throw new InvalidOperationException(key + " has an unsupported SMC format.");
    }

    private static string RestoreFanAuto(Smc handle, string mode)
    {
        string lastError = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (ReadNumber(handle, mode) == 0)
                    return null;
            }
            catch (Exception ex) { lastError = ex.Message; }

            try
            {
                WriteFanKey(handle, mode, new byte[] { 0 });
                if (ReadNumber(handle, mode) == 0)
                    return null;
                lastError = "SMC still reports manual mode.";
            }
            catch (Exception ex) { lastError = ex.Message; }
            Thread.Sleep(150);
        }
        return lastError;
    }

    private static void WriteFanKey(Smc smc, string key, byte[] value)
    {
        if (!((key == "F0Md" || key == "F1Md") && value.Length == 1 && value[0] <= 1)
            && !((key == "F0Tg" || key == "F1Tg") && value.Length == 4))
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
