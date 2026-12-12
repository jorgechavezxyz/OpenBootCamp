using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

internal static class StartupFirmware
{
    private const string Global = "{8BE4DF61-93CA-11D2-AA0D-00E098032B8C}";

    internal static bool UsesUefi()
    {
        uint type;
        return GetFirmwareType(out type) && type == 2;
    }

    internal static List<StartupEntry> ReadEntries()
    {
        return WithPrivilege(delegate
        {
            byte[] order = Read("BootOrder", true);
            var entries = new List<StartupEntry>();
            if (order == null)
                return entries;
            if (order.Length % 2 != 0)
                throw new InvalidDataException("UEFI returned an invalid BootOrder length.");

            var seen = new HashSet<ushort>();
            for (int offset = 0; offset < order.Length; offset += 2)
            {
                ushort id = BitConverter.ToUInt16(order, offset);
                if (!seen.Add(id))
                    continue;
                byte[] data = Read(OptionName(id), true);
                if (data != null)
                    entries.Add(StartupEntry.Parse(id, data));
            }
            return entries;
        });
    }

    internal static bool QueueForNextBoot(StartupEntry entry)
    {
        if (!entry.MacLoader || !StartupEntry.ApplePartitions().Contains(entry.Partition))
            throw new InvalidOperationException("The selected macOS partition is unavailable.");

        return WithPrivilege(delegate
        {
            if (!Read(OptionName(entry.Id), false).SequenceEqual(entry.Data))
                throw new InvalidOperationException("The selected firmware entry changed. Reopen Startup Disk.");

            byte[] requested = BitConverter.GetBytes(entry.Id);
            byte[] pending = Read("BootNext", true);
            if (pending != null)
            {
                if (pending.SequenceEqual(requested))
                    return false;
                // A leftover one-time choice (from Windows or another tool) is replaced by the one picked here.
                TouchBarLog.Write("Startup disk: replacing a pending one-time boot option.");
            }

            Set("BootNext", requested, 7);
            byte[] confirmed = Read("BootNext", false);
            if (!confirmed.SequenceEqual(requested))
                throw new IOException("Firmware did not confirm the requested next boot.");
            return true;
        });
    }

    internal static void UnqueueFailedRestart(StartupEntry entry)
    {
        WithPrivilege(delegate
        {
            byte[] pending = Read("BootNext", true);
            if (pending != null && pending.SequenceEqual(BitConverter.GetBytes(entry.Id)))
            {
                Set("BootNext", null, 0);
                if (Read("BootNext", true) != null)
                    throw new IOException("The queued firmware boot could not be cleared.");
            }
            return true;
        });
    }

    private static string OptionName(ushort id) { return "Boot" + id.ToString("X4"); }

    private static byte[] Read(string name, bool missingAllowed)
    {
        var bytes = new byte[65536];
        uint attributes;
        uint size = GetFirmwareEnvironmentVariableEx(name, Global, bytes, (uint)bytes.Length, out attributes);
        if (size == 0)
        {
            int error = Marshal.GetLastWin32Error();
            if (missingAllowed && error == 203)
                return null;
            throw new Win32Exception(error, "Reading EFI " + name + " failed. " + new Win32Exception(error).Message);
        }
        Array.Resize(ref bytes, (int)size);
        return bytes;
    }

    private static void Set(string name, byte[] bytes, uint attributes)
    {
        if (!SetFirmwareEnvironmentVariableEx(name, Global, bytes, bytes == null ? 0u : (uint)bytes.Length, attributes))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "Updating EFI " + name + " failed. " + new Win32Exception(error).Message);
        }
    }

    private static T WithPrivilege<T>(Func<T> operation)
    {
        IntPtr token;
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            Luid privilege;
            if (!LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out privilege))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var requested = new TokenPrivileges { Count = 1, Id = privilege, Attributes = 2 };
            TokenPrivileges previous;
            int returned;
            bool adjusted = AdjustTokenPrivileges(token, false, ref requested, Marshal.SizeOf(typeof(TokenPrivileges)),
                out previous, out returned);
            int error = Marshal.GetLastWin32Error();
            if (!adjusted || error == 1300)
                throw new Win32Exception(error, "Administrator access is required to inspect firmware boot options.");
            try { return operation(); }
            finally { RestoreTokenPrivileges(token, false, ref previous, 0, IntPtr.Zero, IntPtr.Zero); }
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { internal uint Low; internal int High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { internal uint Count; internal Luid Id; internal uint Attributes; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFirmwareType(out uint type);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFirmwareEnvironmentVariableEx(string name, string vendor, [Out] byte[] bytes, uint size, out uint attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFirmwareEnvironmentVariableEx(string name, string vendor, byte[] bytes, uint size, uint attributes);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string system, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges requested,
        int bufferLength, out TokenPrivileges previous, out int returnLength);
    [DllImport("advapi32.dll", EntryPoint = "AdjustTokenPrivileges", SetLastError = true)]
    private static extern bool RestoreTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges requested,
        int bufferLength, IntPtr previous, IntPtr returnLength);
}
