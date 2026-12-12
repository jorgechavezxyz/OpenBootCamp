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
        internal long StartLba, SizeLba, Bytes;
        internal string Name = "macOS";
        internal string File;     // null: the firmware finds the loader itself (macOS); else a loader path such as \EFI\fedora\shimx64.efi
        internal bool MacOS;
        public override string ToString() { return Name; }
    }

    // The macOS partition on this Mac (APFS container or HFS+ volume), or null.
    internal static Target Find()
    {
        foreach (Target t in Partitions()) if (t.MacOS) return t;
        return null;
    }

    // What the Mac can start: each macOS partition (APFS before HFS+), then the other operating
    // systems the firmware has entries for (Linux, other Windows installs). Reading firmware entries
    // needs administrator rights; without them only macOS partitions are listed.
    internal static List<Target> Choices()
    {
        var list = new List<Target>();
        List<Target> parts = Partitions();
        foreach (Target t in parts) if (t.MacOS) list.Add(t);
        try
        {
            List<StartupEntry> entries = StartupFirmware.ReadEntries();
            FirmwareReadable = true;
            foreach (StartupEntry e in entries)
            {
                if (e.Partition == Guid.Empty || String.IsNullOrEmpty(e.FilePath)) continue;
                string file = e.FilePath;
                if (file.EndsWith(@"\System\Library\CoreServices\boot.efi", StringComparison.OrdinalIgnoreCase)) continue;   // macOS: listed above
                if (file.IndexOf(@"\EFI\Microsoft\", StringComparison.OrdinalIgnoreCase) >= 0 && e.Description.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // this Windows
                Target p = parts.Find(x => x.Partition == e.Partition);
                if (p == null) continue;   // not on the internal disk
                list.Add(new Target { Disk = p.Disk, Number = p.Number, Partition = p.Partition, StartLba = p.StartLba, SizeLba = p.SizeLba, Bytes = p.Bytes,
                    Name = e.Description.Trim().Length > 0 ? e.Description.Trim() : file, File = file });
            }
        }
        catch (Exception ex) { FirmwareReadable = false; TouchBarLog.Write("Startup entries: " + ex.Message); }
        int macs = 0;
        foreach (Target t in list) if (t.MacOS) macs++;
        if (macs > 1)
            foreach (Target t in list)
                if (t.MacOS) t.Name = "macOS on partition " + t.Number + " (" + (t.Bytes / 1000000000L) + " GB)";
        return list;
    }

    // Firmware entries need administrator rights: --boot-entries <file> (elevated) writes the
    // non-macOS choices as "partition<TAB>loader<TAB>name" lines; the app then reads them back.
    internal static bool FirmwareReadable;

    internal static int WriteEntries(string token)
    {
        var lines = new List<string>();
        foreach (Target t in Choices())
            if (!t.MacOS) lines.Add(t.Partition.ToString("D") + "\t" + t.File + "\t" + t.Name.Replace("\t", " "));
        HelperOutput.Write(token, lines);
        return 0;
    }

    internal static List<Target> ReadEntries(string[] lines)
    {
        var list = new List<Target>();
        List<Target> parts = Partitions();
        foreach (string line in lines)
        {
            string[] f = line.Split('\t');
            Guid id;
            if (f.Length < 3 || !Guid.TryParse(f[0], out id)) continue;
            Target p = parts.Find(x => x.Partition == id);
            if (p == null) continue;
            list.Add(new Target { Disk = p.Disk, Number = p.Number, Partition = id, StartLba = p.StartLba, SizeLba = p.SizeLba, Bytes = p.Bytes, File = f[1], Name = f[2] });
        }
        return list;
    }

    // Every partition on the disk Windows runs from; macOS ones marked.
    private static List<Target> Partitions()
    {
        var all = new List<Target>();
        try
        {
            // Only the disk Windows runs from: the firmware path we build points at that disk's controller,
            // so a macOS volume on an external or second disk can't be described this way.
            var sectors = new Dictionary<uint, long>();
            using (var disks = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT Number, LogicalSectorSize FROM MSFT_Disk WHERE IsBoot = TRUE"))
                foreach (ManagementObject d in disks.Get())
                    using (d) sectors[Convert.ToUInt32(d["Number"])] = Convert.ToInt64(d["LogicalSectorSize"]);
            int apfs = 0;
            using (var parts = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DiskNumber, PartitionNumber, Guid, GptType, Offset, Size FROM MSFT_Partition"))
                foreach (ManagementObject p in parts.Get())
                    using (p)
                    {
                        Guid type, id;
                        if (!Guid.TryParse(Convert.ToString(p["GptType"]), out type)) continue;
                        if (!Guid.TryParse(Convert.ToString(p["Guid"]), out id)) continue;
                        uint disk = Convert.ToUInt32(p["DiskNumber"]);
                        long sector;
                        if (!sectors.TryGetValue(disk, out sector) || sector <= 0) continue;
                        var found = new Target
                        {
                            Disk = (int)disk, Number = Convert.ToInt32(p["PartitionNumber"]), Partition = id,
                            StartLba = Convert.ToInt64(p["Offset"]) / sector, SizeLba = Convert.ToInt64(p["Size"]) / sector,
                            MacOS = type == Apfs || type == Hfs, Bytes = Convert.ToInt64(p["Size"])
                        };
                        if (type == Apfs) all.Insert(apfs++, found);   // modern macOS first; HFS+ only after
                        else all.Add(found);
                    }
        }
        catch (Exception ex) { TouchBarLog.Write("Partition lookup: " + ex.Message); }
        return all;
    }

    // The partition GUID of a device path's HD node, or Guid.Empty.
    internal static Guid PathPartition(byte[] path)
    {
        for (int i = 0; path != null && i + 4 <= path.Length; )
        {
            int length = path[i + 2] | path[i + 3] << 8;
            if (path[i] == 0x7F || length < 4 || i + length > path.Length) break;
            if (path[i] == 0x04 && path[i + 1] == 0x01 && length == 42 && path[i + 41] == 2)
            {
                var g = new byte[16];
                Array.Copy(path, i + 24, g, 0, 16);
                return new Guid(g);
            }
            i += length;
        }
        return Guid.Empty;
    }

    // The device path inside an EFI load option (Boot####): after the attributes, the path
    // length and the NUL-terminated UTF-16 description.
    internal static byte[] LoadOptionPath(byte[] option)
    {
        if (option == null || option.Length < 8) return null;
        int length = option[4] | option[5] << 8, i = 6;
        while (i + 1 < option.Length && (option[i] != 0 || option[i + 1] != 0)) i += 2;
        i += 2;
        if (i + length > option.Length) return null;
        var path = new byte[length];
        Array.Copy(option, i, path, 0, length);
        return path;
    }

    // A stored path to a partition on the disk Windows runs from, with its controller part, to
    // build new paths on. The startup disk macOS last chose may be an external drive: its
    // controller part would point the firmware at the wrong disk, so it is only used when its
    // partition is on this disk.
    private static byte[] BasePath(int disk)
    {
        var internalParts = new HashSet<Guid>();
        foreach (Target p in Partitions()) if (p.Disk == disk) internalParts.Add(p.Partition);
        var candidates = new List<byte[]> { Read("efi-boot-device-data"), Read("efi-boot-next-data") };
        try { foreach (StartupEntry e in StartupFirmware.ReadEntries()) candidates.Add(LoadOptionPath(e.Data)); }
        catch (Exception) { }
        foreach (byte[] c in candidates)
        {
            if (c == null || !internalParts.Contains(PathPartition(c))) continue;
            if (c.Length > 0 && c[0] == 0x04) continue;   // starts at the HD node: no controller part to reuse
            return c;
        }
        return null;
    }

    // efi-boot-next-data: the controller path the firmware already stored (everything before its
    // HD node), then an HD node for the partition and the end node.
    internal static byte[] DevicePath(byte[] existing, int number, long startLba, long sizeLba, Guid partition)
    {
        return DevicePath(existing, number, startLba, sizeLba, partition, null);
    }

    internal static byte[] DevicePath(byte[] existing, int number, long startLba, long sizeLba, Guid partition, string file)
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
        if (!String.IsNullOrEmpty(file))
        {
            // Media file path node: the loader on that partition (UTF-16, NUL-terminated).
            byte[] name = Encoding.Unicode.GetBytes(file + "\0");
            path.AddRange(new byte[] { 0x04, 0x04 });
            path.AddRange(BitConverter.GetBytes((ushort)(4 + name.Length)));
            path.AddRange(name);
        }
        path.AddRange(new byte[] { 0x7F, 0xFF, 0x04, 0x00 });
        return path.ToArray();
    }

    internal static byte[] Xml(Guid partition, int disk, int number)
    {
        return Xml(partition, disk, number, null);
    }

    // As bless writes it; a loader file adds a MediaFilePath entry.
    internal static byte[] Xml(Guid partition, int disk, int number, string file)
    {
        string xml = "<array><dict><key>IOMatch</key><dict><key>IOProviderClass</key><string>IOMedia</string>"
            + "<key>IOPropertyMatch</key><dict><key>UUID</key><string>" + partition.ToString().ToUpperInvariant()
            + "</string></dict></dict><key>BLLastBSDName</key><string>disk" + disk + "s" + number + "</string></dict>"
            + (String.IsNullOrEmpty(file) ? "" : "<dict><key>IOEFIDevicePathType</key><string>MediaFilePath</string><key>Path</key><string>"
                + System.Security.SecurityElement.Escape(file) + "</string></dict>")
            + "</array>";
        var bytes = new byte[xml.Length + 1];
        Encoding.ASCII.GetBytes(xml).CopyTo(bytes, 0);
        return bytes;
    }

    // Elevated (--restart-macos [partition guid [loader path]]): queue that system for the next boot only, then restart.
    internal static int RunElevated() { return RunElevated(null, null); }

    internal static int RunElevated(string partition, string file) { return RunElevated(partition, file, false); }

    // persistent: like macOS's Startup Disk, make it the default (efi-boot-device) instead of a
    // one-time boot, without restarting. The firmware's previous value is saved first, so
    // RestoreDefault() can put Windows back.
    internal static int RunElevated(string partition, string file, bool persistent)
    {
        bool queued = false;
        try
        {
            Target t;
            if (partition == null) t = Find();
            else
            {
                Guid id = new Guid(partition);
                t = Partitions().Find(x => x.Partition == id);
                if (t != null && !String.IsNullOrEmpty(file))
                {
                    // Only a loader the firmware itself lists for that partition.
                    if (!Choices().Exists(c => c.Partition == id && String.Equals(c.File, file, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("The firmware has no startup entry for " + file + ".");
                    t.File = file;
                }
                else if (t != null && !t.MacOS) t = null;
            }
            if (t == null) throw new InvalidOperationException(partition == null ? "macOS is not installed on this Mac." : "That startup volume is no longer on this Mac.");
            EnablePrivilege();
            byte[] stored = BasePath(t.Disk);
            if (stored == null) throw new InvalidOperationException("The firmware has no stored path to this Mac's internal disk to base the startup path on.");
            byte[] data = DevicePath(stored, t.Number, t.StartLba, t.SizeLba, t.Partition, t.File);
            byte[] xml = Xml(t.Partition, 0, t.Number, t.File);
            if (persistent)
            {
                SaveDefault();
                byte[] oldDevice = Read("efi-boot-device"), oldData = Read("efi-boot-device-data");
                try
                {
                    Write("efi-boot-device-data", data);
                    Write("efi-boot-device", xml);
                    byte[] kept = Read("efi-boot-device-data"), keptXml = Read("efi-boot-device");
                    if (kept == null || !Same(kept, data) || keptXml == null || !Same(keptXml, xml))
                        throw new InvalidOperationException("The firmware did not keep the startup disk setting.");
                }
                catch
                {
                    // Never leave the new path beside the old XML: put both back as they were.
                    try { if (oldData != null) Write("efi-boot-device-data", oldData); else Clear("efi-boot-device-data"); } catch (Exception) { }
                    try { if (oldDevice != null) Write("efi-boot-device", oldDevice); else Clear("efi-boot-device"); } catch (Exception) { }
                    throw;
                }
                using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(SavedKey))
                    key.SetValue("Written", data, Microsoft.Win32.RegistryValueKind.Binary);
                TouchBarLog.Write("Startup disk set to partition " + t.Number + " (" + t.Partition + ").");
                System.Windows.Forms.MessageBox.Show(t.Name + " is now the startup disk. The Mac starts it every time until you choose Windows again (in openbootcamp, or in macOS's Startup Disk settings).",
                    "Startup Disk", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                return 0;
            }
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

    private const string SavedKey = @"SOFTWARE\openbootcamp\StartupDisk";

    // Keeps the firmware's own startup disk (Windows, as Boot Camp set it) the first time it is changed.
    private static void SaveDefault()
    {
        using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(SavedKey))
        {
            // Saved before, and the firmware still holds what openbootcamp wrote: keep that snapshot.
            // If something else (macOS's Startup Disk) changed it since, its choice is the new default.
            byte[] written = key.GetValue("Written") as byte[], current = Read("efi-boot-device-data");
            if (key.GetValue("Saved") != null && (written == null || (current != null && Same(current, written)))) return;
            key.DeleteValue("Device", false);
            key.DeleteValue("Data", false);
            byte[] device = Read("efi-boot-device"), data = Read("efi-boot-device-data");
            if (device != null) key.SetValue("Device", device, Microsoft.Win32.RegistryValueKind.Binary);
            if (data != null) key.SetValue("Data", data, Microsoft.Win32.RegistryValueKind.Binary);
            key.SetValue("Saved", 1, Microsoft.Win32.RegistryValueKind.DWord);
        }
    }

    // Elevated (--startup-disk-windows): back to the startup disk saved before openbootcamp changed it.
    internal static int RestoreDefault() { return RestoreDefault(false); }

    internal static int RestoreDefault(bool quiet)
    {
        try
        {
            EnablePrivilege();
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SavedKey, true))
            {
                if (key == null || key.GetValue("Saved") == null)
                    throw new InvalidOperationException("openbootcamp hasn't changed the startup disk, so there is nothing to undo. Use macOS's Startup Disk settings if another system set it.");
                byte[] device = key.GetValue("Device") as byte[], data = key.GetValue("Data") as byte[];
                if (data != null) Write("efi-boot-device-data", data); else Clear("efi-boot-device-data");
                if (device != null) Write("efi-boot-device", device); else Clear("efi-boot-device");
            }
            bool hadDefault;
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SavedKey))
                hadDefault = key != null && key.GetValue("Data") != null;
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(SavedKey, false);
            TouchBarLog.Write("Startup disk restored to the saved default.");
            if (!quiet)
                System.Windows.Forms.MessageBox.Show(hadDefault ? "Windows is the startup disk again."
                    : "The startup disk setting was cleared, so the Mac uses its built-in order again. If it doesn't start Windows, hold Option at startup and choose Windows once.",
                    "Startup Disk", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            TouchBarLog.Write("Startup disk restore failed: " + ex.Message);
            if (!quiet) System.Windows.Forms.MessageBox.Show(ex.Message, "Startup Disk", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static bool ChangedDefault
    {
        get
        {
            try { using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SavedKey)) return key != null && key.GetValue("Saved") != null; }
            catch (Exception) { return false; }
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
