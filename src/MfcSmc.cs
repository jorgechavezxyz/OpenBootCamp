using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// An open SMC connection: the Macs Fan Control driver or PawnIO with the AppleT2Smc module.
internal sealed class Smc : IDisposable
{
    internal SafeFileHandle Handle { get; private set; }
    internal readonly bool Mfc;
    internal Smc(SafeFileHandle handle, bool mfc) { Handle = handle; Mfc = mfc; }
    public void Dispose() { Handle.Dispose(); }

    // The Macs Fan Control driver allows one handle at a time: a long-running user (fan control)
    // lets go between ticks so readings, the charge limit and the service can use it.
    internal void Pause() { if (Mfc) Handle.Dispose(); }

    internal void Resume()
    {
        if (!Mfc || !Handle.IsClosed) return;
        SafeFileHandle h = MfcSmc.Open();
        if (h == null) throw new System.IO.IOException("The Apple SMC stayed busy.");
        Handle = h;
    }
}

// The signed Apple SMC driver installed with Macs Fan Control (service "AppleSMC", \\.\APPLESMC).
// Unlike PawnIO it opens without administrator rights, so fan reading and control work for a
// standard user. The openbootcamp service starts the driver at boot.
//   IOCTL 0x220000: in key[4]               -> out value bytes (returned = data length)
//   IOCTL 0x220004: in key[4], length, data -> writes the key
// It reports no type, so the type is inferred from the key and length.
internal static class MfcSmc
{
    // The driver allows one open handle at a time: a second open while another reading is in
    // flight fails with "access denied", which still means the driver is there.
    // Decided from the driver's service, so the check never takes the handle from a real user.
    internal static bool Available()
    {
        try
        {
            using (var s = new System.ServiceProcess.ServiceController("AppleSMC"))
                return s.Status == System.ServiceProcess.ServiceControllerStatus.Running;
        }
        catch (InvalidOperationException) { return false; }   // not installed
    }

    // Null when the driver isn't installed or running. Waits up to 1.5 s while another
    // reading (this app, its worker or the service) holds the driver's single handle.
    internal static SafeFileHandle Open()
    {
        for (int attempt = 0; ; attempt++)
        {
            SafeFileHandle h = CreateFile(@"\\.\APPLESMC", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            h.Dispose();
            if (error != 5 || attempt >= 100) return null;   // up to 5 s: fan control's setup holds the single handle that long
            System.Threading.Thread.Sleep(50);
        }
    }

    // Same contract as the PawnIO reader: command 0x13 = key info (length, 4-char type), 0x10 = data.
    internal static byte[] ReadKey(SafeFileHandle h, long command, string key, int length)
    {
        byte[] data = Read(h, key);
        if (command == 0x13)
        {
            var info = new byte[6];
            info[0] = (byte)data.Length;
            Encoding.ASCII.GetBytes(TypeOf(key, data.Length)).CopyTo(info, 1);
            return info;
        }
        if (data.Length < length)
            throw new InvalidOperationException("The SMC returned incomplete data for " + key + ".");
        if (data.Length == length) return data;
        var part = new byte[length];
        Array.Copy(data, part, length);
        return part;
    }

    private static byte[] Read(SafeFileHandle h, string key)
    {
        var output = new byte[48];
        uint returned;
        if (!DeviceIoControl(h, 0x220000, Encoding.ASCII.GetBytes(key), 4, output, (uint)output.Length, out returned, IntPtr.Zero))
            throw new InvalidOperationException("Read SMC key " + key + " failed (" + Marshal.GetLastWin32Error() + ").");
        if (returned < 1 || returned > 32)
            throw new InvalidOperationException("The SMC returned an invalid data length for " + key + ".");
        var data = new byte[returned];
        Array.Copy(output, data, (int)returned);
        return data;
    }

    internal static void Write(SafeFileHandle h, string key, byte[] value)
    {
        var input = new byte[5 + value.Length];
        Encoding.ASCII.GetBytes(key).CopyTo(input, 0);
        input[4] = (byte)value.Length;
        value.CopyTo(input, 5);
        var output = new byte[4];
        uint returned;
        if (!DeviceIoControl(h, 0x220004, input, (uint)input.Length, output, 4, out returned, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Write SMC key " + key + " failed.");
    }

    private static string TypeOf(string key, int length)
    {
        if (length == 1) return "ui8 ";
        if (length == 4) return "flt ";
        if (length == 2)
        {
            if (key.StartsWith("T", StringComparison.Ordinal)) return "sp78";
            // Older Macs store fan speeds as fpe2 (RPM × 4, big-endian).
            if (key.Length == 4 && key[0] == 'F' && Char.IsDigit(key[1]) && "Ac Mn Mx Tg Sf".Contains(key.Substring(2))) return "fpe2";
            return "ui16";
        }
        return "????";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
