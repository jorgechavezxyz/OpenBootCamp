using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal sealed class CoolingReading
{
    internal readonly double[] Speeds;
    internal readonly double? Temperature;
    internal readonly string Sensor;

    internal CoolingReading(double[] speeds, double? temperature, string sensor)
    {
        Speeds = speeds;
        Temperature = temperature;
        Sensor = sensor;
    }
}

internal static partial class CoolingHardware
{
    private const uint PawnDeviceType = 41394u << 16;
    private const uint LoadModule = PawnDeviceType | (0x821u << 2);
    private const uint ExecuteFunction = PawnDeviceType | (0x841u << 2);
    private const string ModuleHash = "127DC1D3E58B41D2397772669736E9F366A0908FC2EA16745DDF74E685766821";

    internal static byte[] FindModule()
    {
        foreach (string folder in new[] { CoolingSetup.Cache, AppDomain.CurrentDomain.BaseDirectory })
        {
            string path = Path.Combine(folder, "AppleT2Smc.bin");
            if (!File.Exists(path))
                continue;
            byte[] bytes = File.ReadAllBytes(path);
            if (ValidModule(bytes))
                return bytes;
        }
        return null;
    }

    internal static void CheckModule(byte[] module)
    {
        if (!ValidModule(module))
            throw new InvalidDataException("AppleT2Smc.bin did not match the official module checksum.");
    }

    private static bool ValidModule(byte[] module)
    {
        using (var sha = SHA256.Create())
        {
            string hash = BitConverter.ToString(sha.ComputeHash(module)).Replace("-", "");
            return String.Equals(hash, ModuleHash, StringComparison.Ordinal);
        }
    }

    private static SafeFileHandle OpenDriver()
    {
        return CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
    }

    internal static bool DriverMissing()
    {
        using (var handle = OpenDriver())
        {
            int error = Marshal.GetLastWin32Error();
            return handle.IsInvalid && (error == 2 || error == 3);
        }
    }

    internal sealed class SmcBusyException : InvalidOperationException
    {
        internal SmcBusyException() : base("The Apple SMC is busy. The next reading will retry.") { }
    }

    internal static CoolingReading ReadCooling()
    {
        using (var handle = OpenCoolingSession())
        {
            int count = FanCount(handle);
            var speeds = new double[count];
            for (int fan = 0; fan < count; fan++) speeds[fan] = ReadSpeed(handle, "F" + fan + "Ac");
            foreach (string key in CpuSensors)
            {
                double? temperature = ReadTemperature(handle, key);
                if (temperature.HasValue)
                    return new CoolingReading(speeds, temperature, "CPU (" + key + ")");
            }
            return new CoolingReading(speeds, null, null);
        }
    }

    internal static string ReadFanDetails()
    {
        using (var handle = OpenCoolingSession())
        {
            int count = FanCount(handle);
            bool forceBits = UsesForceBits(handle);
            var report = new StringBuilder();
            for (int fan = 0; fan < count; fan++)
            {
                string key = "F" + fan;
                double? mode;
                try { mode = ModeOf(handle, fan, forceBits); }
                catch (InvalidOperationException) { mode = null; }
                string name = mode == 0 ? "Automatic" : mode == 1 ? "Manual"
                    : mode.HasValue ? "Unrecognized (" + mode.Value + ")" : "Unavailable";
                report.AppendLine("Fan " + (fan + 1) + " · " + name);
                report.AppendLine("Minimum: " + FormatRpm(TryFanValue(handle, key + "Mn")));
                report.AppendLine("Maximum: " + FormatRpm(TryFanValue(handle, key + "Mx")));
                report.AppendLine("Target: " + FormatRpm(TryFanValue(handle, key + "Tg")));
                report.AppendLine();
            }
            return report.ToString().TrimEnd();
        }
    }

    private static string FormatRpm(double? rpm)
    {
        return rpm.HasValue && rpm.Value >= 0 && rpm.Value <= 16383
            ? rpm.Value.ToString("N0") + " RPM" : "Unavailable";
    }

    private static double? TryFanValue(Smc handle, string key)
    {
        try { return ReadNumber(handle, key); }
        catch (InvalidOperationException) { return null; }
    }

    private static Smc OpenCoolingSession()
    {
        // Preferred: the signed Apple SMC driver from Macs Fan Control (no administrator rights).
        SafeFileHandle mfc = MfcSmc.Open();
        if (mfc != null) return new Smc(mfc, true);
        // Installed but its single handle is held elsewhere (fan control, the service): not a missing
        // driver, so don't fall back to PawnIO or ask for setup.
        if (MfcSmc.Available()) throw new SmcBusyException();
        if (!MacModels.Current.T2)
            throw new InvalidOperationException("Fan control on this Mac needs the Apple SMC driver from Macs Fan Control. Re-run the openbootcamp installer and tick it.");
        byte[] module = FindModule();
        if (module == null)
            throw new InvalidOperationException("Set up cooling to download the signed Apple T2 module.");

        SafeFileHandle handle = OpenDriver();
        try
        {
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2 || error == 3)
                    throw new InvalidOperationException("PawnIO is unavailable. Install or start the official PawnIO driver.");
                if (error == 5)
                    throw new Win32Exception(5, "Windows requires administrator access to read the fans.");
                throw DriverError("Open PawnIO", error);
            }

            uint returned;
            if (!DeviceIoControl(handle, LoadModule, module, (uint)module.Length, null, 0, out returned, IntPtr.Zero))
                throw DriverError("Load Apple T2 SMC module", Marshal.GetLastWin32Error());

            return new Smc(handle, false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static double? ReadTemperature(Smc handle, string key)
    {
        try
        {
            byte[] info = ReadKey(handle, 0x13, key, 6);
            string type = Encoding.ASCII.GetString(info, 1, 4).TrimEnd(' ', '\0');
            int length = info[0];
            if (!(type == "sp78" && length == 2) && !(type == "flt" && length == 4))
                return null;

            double value = DecodeNumber(type, ReadKey(handle, 0x10, key, length));
            return value > 0 && value <= 125 ? (double?)value : null;
        }
        catch (InvalidOperationException)
        {
            // The reference keys are optional across Intel Mac models.
            return null;
        }
    }

    private static double ReadSpeed(Smc handle, string key)
    {
        double rpm = ReadNumber(handle, key);
        if (Double.IsNaN(rpm) || rpm < 0 || rpm > 16383)
            throw new InvalidOperationException("The SMC returned an invalid fan speed for " + key + ".");
        return rpm;
    }

    private static double ReadNumber(Smc handle, string key)
    {
        byte[] info = ReadKey(handle, 0x13, key, 6);
        int length = info[0];
        if (length < 1 || length > 32)
            throw new InvalidOperationException("The SMC returned an invalid data length for " + key + ".");
        return DecodeNumber(Encoding.ASCII.GetString(info, 1, 4), ReadKey(handle, 0x10, key, length));
    }

    internal static double DecodeNumber(string type, byte[] value)
    {
        type = type.TrimEnd(' ', '\0');
        if ((type == "ui8" || type == "flag") && value.Length == 1)
            return value[0];
        if (type == "ui16" && value.Length == 2)
            return value[0] * 256 + value[1];
        if (type == "fpe2" && value.Length == 2)
            return (value[0] * 256 + value[1]) / 4.0;
        if (type == "sp78" && value.Length == 2)
            return unchecked((short)(value[0] * 256 + value[1])) / 256.0;
        if (type == "flt" && value.Length == 4)
            return BitConverter.ToSingle(value, 0);

        throw new InvalidOperationException("Unsupported SMC number format: " + type.Trim() + ".");
    }

    private static byte[] ReadKey(Smc smc, long command, string key, int length)
    {
        if (smc.Mfc) return MfcSmc.ReadKey(smc.Handle, command, key, length);
        SafeFileHandle handle = smc.Handle;
        const int nameLength = 32;
        var input = new byte[nameLength + 3 * sizeof(long)];
        Encoding.ASCII.GetBytes("ioctl_smc_read").CopyTo(input, 0);
        long packedKey = BitConverter.ToUInt32(Encoding.ASCII.GetBytes(key), 0);
        Buffer.BlockCopy(new[] { command, packedKey, (long)length }, 0, input, nameLength, 3 * sizeof(long));

        var output = new byte[32 * sizeof(long)];
        uint returned;
        if (!DeviceIoControl(handle, ExecuteFunction, input, (uint)input.Length, output, (uint)output.Length, out returned, IntPtr.Zero))
            throw DriverError("Read SMC key " + key, Marshal.GetLastWin32Error());
        if (returned < length * sizeof(long))
            throw new InvalidOperationException("PawnIO returned incomplete data for " + key + ".");

        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = output[i * sizeof(long)];
        return bytes;
    }

    private static Exception DriverError(string operation, int error)
    {
        return new InvalidOperationException(operation + " failed (" + error + "). " + new Win32Exception(error).Message);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}

