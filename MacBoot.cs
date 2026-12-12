using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

// "Restart in macOS", done the way Apple's firmware expects it. On these Macs the startup disk
// lives in Apple's NVRAM namespace (7C436110-AB2A-4BBB-A880-FE41995C9F82), as macOS `bless` writes it:
//   efi-boot-device / efi-boot-device-data : the persistent startup disk (XML IOMatch + EFI device path)
//   efi-boot-next   / efi-boot-next-data   : a one-time next boot, same format
// Boot Camp's own Boot0080 entry ("Boot Camp") stays the default, so after one boot into macOS the
// Mac returns to Windows unless macOS changes the startup disk. The device path is the same NVMe
// path the firmware already stored, with the HD node pointing at the macOS partition.
internal static class MacBoot
{
    internal const string AppleGuid = "{7C436110-AB2A-4BBB-A880-FE41995C9F82}";
    private static readonly Guid Apfs = new Guid("7c3457ef-0000-11aa-aa11-00306543ecac");
    private static readonly Guid Hfs = new Guid("48465300-0000-11aa-aa11-00306543ecac");

    internal sealed class Target
    {
        internal int Disk, Number;
        internal Guid Partition;
        internal long StartLba, SizeLba;
    }

    // The macOS partition on this Mac (APFS container or HFS+ volume), or null.
    internal static Target Find()
    {
        try
        {
            // Only the disk Windows runs from: the firmware path we build points at that disk's controller,
            // so a macOS volume on an external or second disk can't be described this way.
            var sectors = new Dictionary<uint, long>();
            using (var disks = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT Number, LogicalSectorSize FROM MSFT_Disk WHERE IsBoot = TRUE"))
                foreach (ManagementObject d in disks.Get())
                    using (d) sectors[Convert.ToUInt32(d["Number"])] = Convert.ToInt64(d["LogicalSectorSize"]);
            Target hfs = null;
            using (var parts = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DiskNumber, PartitionNumber, Guid, GptType, Offset, Size FROM MSFT_Partition"))
                foreach (ManagementObject p in parts.Get())
                    using (p)
                    {
                        Guid type, id;
                        if (!Guid.TryParse(Convert.ToString(p["GptType"]), out type) || (type != Apfs && type != Hfs)) continue;
                        if (!Guid.TryParse(Convert.ToString(p["Guid"]), out id)) continue;
                        uint disk = Convert.ToUInt32(p["DiskNumber"]);
                        long sector;
                        if (!sectors.TryGetValue(disk, out sector) || sector <= 0) continue;
                        var found = new Target
                        {
                            Disk = (int)disk, Number = Convert.ToInt32(p["PartitionNumber"]), Partition = id,
                            StartLba = Convert.ToInt64(p["Offset"]) / sector, SizeLba = Convert.ToInt64(p["Size"]) / sector
                        };
                        if (type == Apfs) return found;   // modern macOS; an HFS+ volume is only a fallback
                        if (hfs == null) hfs = found;
                    }
            return hfs;
        }
        catch (Exception ex) { TouchBarLog.Write("macOS partition lookup: " + ex.Message); }
        return null;
    }

    // efi-boot-next-data: the controller path the firmware already stored (everything before its
    // HD node), then an HD node for the partition and the end node.
    internal static byte[] DevicePath(byte[] existing, int number, long startLba, long sizeLba, Guid partition)
    {
        int hd = -1;
        for (int i = 0; i + 4 <= existing.Length; )
        {
            int length = existing[i + 2] | existing[i + 3] << 8;
            if (existing[i] == 0x04 && existing[i + 1] == 0x01) { hd = i; break; }
            if (existing[i] == 0x7F || length < 4) break;
            i += length;
        }
        if (hd <= 0) throw new InvalidOperationException("The stored startup-disk path has no disk controller part.");
        var path = new List<byte>(existing.Length);
        for (int i = 0; i < hd; i++) path.Add(existing[i]);
        path.AddRange(new byte[] { 0x04, 0x01, 42, 0 });
        path.AddRange(BitConverter.GetBytes((uint)number));
        path.AddRange(BitConverter.GetBytes((ulong)startLba));
        path.AddRange(BitConverter.GetBytes((ulong)sizeLba));
        path.AddRange(partition.ToByteArray());
        path.Add(0x02);   // GPT
        path.Add(0x02);   // GUID signature
        path.AddRange(new byte[] { 0x7F, 0xFF, 0x04, 0x00 });
        return path.ToArray();
    }

    internal static byte[] Xml(Guid partition, int disk, int number)
    {
        string xml = "<array><dict><key>IOMatch</key><dict><key>IOProviderClass</key><string>IOMedia</string>"
            + "<key>IOPropertyMatch</key><dict><key>UUID</key><string>" + partition.ToString().ToUpperInvariant()
            + "</string></dict></dict><key>BLLastBSDName</key><string>disk" + disk + "s" + number + "</string></dict></array>";
        var bytes = new byte[xml.Length + 1];
        Encoding.ASCII.GetBytes(xml).CopyTo(bytes, 0);
        return bytes;
    }

    // Elevated (--restart-macos): queue macOS for the next boot only, then restart.
    internal static int RunElevated()
    {
        bool queued = false;
        try
        {
            Target t = Find();
            if (t == null) throw new InvalidOperationException("macOS is not installed on this Mac.");
            EnablePrivilege();
            byte[] stored = Read("efi-boot-device-data") ?? Read("efi-boot-next-data");
            if (stored == null) throw new InvalidOperationException("The firmware has no stored startup disk to base the macOS path on.");
            byte[] data = DevicePath(stored, t.Number, t.StartLba, t.SizeLba, t.Partition);
            byte[] xml = Xml(t.Partition, 0, t.Number);
            queued = true;
            // Data first, then the name that makes the firmware use it.
            Write("efi-boot-next-data", data);
            Write("efi-boot-next", xml);
            byte[] check = Read("efi-boot-next-data");
            if (check == null || !Same(check, data)) throw new InvalidOperationException("The firmware did not keep the macOS startup setting.");
            TouchBarLog.Write("Restart in macOS: queued partition " + t.Number + " (" + t.Partition + ").");
            string shutdown = System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using (Process restart = Process.Start(new ProcessStartInfo(shutdown, "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }))
            {
                restart.WaitForExit(15000);
                if (restart.HasExited && restart.ExitCode != 0)
                    throw new InvalidOperationException("Windows did not start the restart (shutdown.exe exit " + restart.ExitCode + ", for example a restart already pending).");
            }
            return 0;
        }
        catch (Exception ex)
        {
            // Never leave macOS queued for some later, unrelated restart.
            if (queued) { Clear("efi-boot-next"); Clear("efi-boot-next-data"); }
            TouchBarLog.Write("Restart in macOS failed: " + ex.Message);
            System.Windows.Forms.MessageBox.Show(ex.Message, "Restart in macOS", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void Clear(string name)
    {
        try { SetFirmwareEnvironmentVariableExW(name, AppleGuid, null, 0, 0); } catch (Exception) { }
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static byte[] Read(string name)
    {
        var buffer = new byte[4096];
        uint attributes;
        uint length = GetFirmwareEnvironmentVariableExW(name, AppleGuid, buffer, (uint)buffer.Length, out attributes);
        if (length == 0) return null;
        var data = new byte[length];
        Array.Copy(buffer, data, (int)length);
        return data;
    }

    private static void Write(string name, byte[] value)
    {
        if (!SetFirmwareEnvironmentVariableExW(name, AppleGuid, value, (uint)value.Length, 7))   // NV | BS | RT
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Writing " + name + " failed.");
    }

    private static void EnablePrivilege()
    {
        IntPtr token;
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var p = new TokenPrivileges { Count = 1, Attributes = 2 };
            if (!LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out p.Luid)) throw new Win32Exception(Marshal.GetLastWin32Error());
            AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero);
            if (Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Firmware access needs administrator rights.");
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges { public int Count; public long Luid; public int Attributes; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFirmwareEnvironmentVariableExW(string name, string guid, byte[] buffer, uint size, out uint attributes);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetFirmwareEnvironmentVariableExW(string name, string guid, byte[] value, uint size, uint attributes);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
