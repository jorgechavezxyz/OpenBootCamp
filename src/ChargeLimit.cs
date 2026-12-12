using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32.SafeHandles;

// Battery charge limit = SMC key BCLM (ui8, percent). The SMC keeps it until an SMC reset,
// and macOS, Linux (applesmc-next: charge_control_end_threshold) and Windows all honour it.
// The signed PawnIO AppleT2Smc module only writes fan keys, so writing goes through the signed
// Apple SMC driver installed with Macs Fan Control (service "AppleSMC", \\.\APPLESMC):
// IOCTL 0x220000 reads (in: key[4]; out: data), 0x220004 writes (in: key[4], length, data).
// Only the service (LocalSystem) calls this; the app asks it over the power pipe.
internal static class ChargeLimit
{
    internal const int Min = 50, Max = 100;
    private static readonly byte[] Key = { (byte)'B', (byte)'C', (byte)'L', (byte)'M' };
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "openbootcamp", "charge.txt");

    internal static bool DriverInstalled()
    {
        try { using (var s = new ServiceController("AppleSMC")) return s.Status >= 0; }
        catch (InvalidOperationException) { return false; }
    }

    private static SafeFileHandle Open()
    {
        if (!DriverInstalled())
            throw new InvalidOperationException("Install Macs Fan Control: its signed SMC driver is needed to change the charge limit.");
        using (var s = new ServiceController("AppleSMC"))
            if (s.Status != ServiceControllerStatus.Running)
            {
                try
                {
                    if (s.Status != ServiceControllerStatus.StartPending) s.Start();
                    s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                }
                catch (Exception ex)
                {
                    s.Refresh();
                    throw new InvalidOperationException("The Apple SMC driver could not be started (" + s.Status + "): " +
                        (ex.InnerException != null ? ex.InnerException.Message : ex.Message));
                }
            }
        SafeFileHandle h = MfcSmc.Open();   // waits while a fan reading holds the driver's single handle
        if (h == null) throw new InvalidOperationException("The Apple SMC driver is busy or not running. Try again.");
        return h;
    }

    internal static int Read()
    {
        using (SafeFileHandle h = Open()) return ReadKey(h);
    }

    private static int ReadKey(SafeFileHandle h)
    {
        var output = new byte[32];
        uint returned;
        if (!DeviceIoControl(h, 0x220000, Key, 4, output, 32, out returned, IntPtr.Zero) || returned < 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Reading the charge limit failed.");
        // Older SMCs without a charge limit return 0 or garbage: treat anything outside 50–100 as "no limit set".
        return output[0] >= Min && output[0] <= Max ? output[0] : Max;
    }

    internal static int Write(int percent)
    {
        if (percent < Min || percent > Max) throw new ArgumentOutOfRangeException("percent", "The charge limit must be 50–100 %.");
        using (SafeFileHandle h = Open())
        {
            var input = new byte[] { Key[0], Key[1], Key[2], Key[3], 1, (byte)percent };
            var output = new byte[4];
            uint returned;
            if (!DeviceIoControl(h, 0x220004, input, (uint)input.Length, output, 4, out returned, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Writing the charge limit failed.");
            int actual = ReadKey(h);
            if (actual != percent) throw new InvalidOperationException("This Mac's SMC did not accept a charge limit (it kept " + actual + " %). Charge limits need a 2016 or later MacBook.");
            Save(percent);
            return actual;
        }
    }

    internal static int Saved()
    {
        try
        {
            int v;
            return Int32.TryParse(File.ReadAllText(SettingsPath).Trim(), out v) && v >= Min && v <= Max ? v : 0;
        }
        catch (Exception) { return 0; }
    }

    private static void Save(int percent)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
        PowerLimitsService.WriteFileSafely(SettingsPath, percent.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Service start: put the saved limit back in case an SMC reset cleared it.
    internal static void Reapply()
    {
        int wanted = Saved();
        if (wanted == 0) return;
        try
        {
            if (Read() != wanted) { Write(wanted); TouchBarLog.Write("Charge limit re-applied: " + wanted + " %."); }
        }
        catch (Exception ex) { TouchBarLog.Write("Charge limit: " + ex.Message); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
