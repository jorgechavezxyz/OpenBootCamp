using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Building blocks for driver management: the inbox pnputil.exe, SetupAPI device properties,
// and System Restore. Nothing here changes a binding on its own; PnpUtil.Run is the only
// method that can, and only when a caller passes a modifying command.

internal sealed class PnpResult
{
    internal string Arguments;
    internal int ExitCode;
    internal string Output;
    internal string Error;

    // pnputil exit codes seen on Windows 10/11.
    internal const int Ok = 0;
    internal const int NoMoreItems = 259;       // ERROR_NO_MORE_ITEMS: no device was updated / no package matched
    internal const int RebootRequired = 3010;   // ERROR_SUCCESS_REBOOT_REQUIRED
    internal const int RebootInitiated = 1641;  // ERROR_SUCCESS_REBOOT_INITIATED

    internal bool Succeeded { get { return ExitCode == Ok || ExitCode == RebootRequired || ExitCode == RebootInitiated; } }
    internal bool NeedsReboot { get { return ExitCode == RebootRequired || ExitCode == RebootInitiated; } }

    public override string ToString()
    {
        return "pnputil " + Arguments + " => " + ExitCode + Environment.NewLine + Output
            + (String.IsNullOrEmpty(Error) ? "" : Environment.NewLine + Error);
    }
}

internal sealed class PnpMatchingDriver
{
    internal string DriverName;     // oemNN.inf or an inbox name such as input.inf
    internal string OriginalName;   // null for inbox packages
    internal string Provider;
    internal string Version;        // "04/07/2022 6.1.8000.6" as printed
    internal string MatchingDeviceId;
    internal string Rank;           // hex as printed, e.g. 00FF0001
    internal string Status;         // "Best Ranked / Installed", "Outranked", ...

    internal bool Installed { get { return Status != null && Status.IndexOf("Installed", StringComparison.OrdinalIgnoreCase) >= 0; } }
    internal bool BestRanked { get { return Status != null && Status.IndexOf("Best Ranked", StringComparison.OrdinalIgnoreCase) >= 0; } }
}

internal sealed class PnpDevice
{
    internal string InstanceId;
    internal string Description;
    internal string ClassName;
    internal string Manufacturer;
    internal string Status;         // "Started", "Disconnected", "Problem" text as printed
    internal string DriverName;     // bound INF published name, null when none
    internal readonly List<string> HardwareIds = new List<string>();
    internal readonly List<string> CompatibleIds = new List<string>();
    internal readonly List<PnpMatchingDriver> MatchingDrivers = new List<PnpMatchingDriver>();
}

internal sealed class PnpPackage
{
    internal string PublishedName;  // oemNN.inf
    internal string OriginalName;
    internal string Provider;
    internal string ClassName;
    internal string Version;
    internal string Signer;
}

internal static class PnpUtil
{
    private static readonly Encoding ConsoleEncoding = GetConsoleEncoding();
    private static Encoding GetConsoleEncoding()
    {
        try { return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch (Exception) { return Encoding.Default; }
    }
    private static readonly string Executable = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
    private static readonly Regex KeyValue = new Regex(@"^(?<indent>\s*)(?<key>[A-Za-z][A-Za-z ]+?)\s*:\s*(?<value>.*)$", RegexOptions.Compiled);
    private static readonly Regex KeyNoColon = new Regex(@"^(?<indent>\s*)(?<key>[A-Za-z][A-Za-z ]+?)\s{2,}(?<value>\S.*)$", RegexOptions.Compiled);

    // Runs pnputil and captures its output. The caller decides whether the command modifies anything.
    internal static PnpResult Run(string arguments, int timeoutMilliseconds = 120000)
    {
        // Redirected console programs write in the OEM code page (437, 850, 932...), not UTF-8.
        var start = new ProcessStartInfo(Executable, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = ConsoleEncoding, StandardErrorEncoding = ConsoleEncoding
        };
        using (var process = Process.Start(start))
        {
            if (process == null)
                throw new InvalidOperationException("Windows did not start pnputil.exe.");
            var output = new StringBuilder();
            var error = new StringBuilder();
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) output.AppendLine(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) error.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(timeoutMilliseconds))
            {
                try { process.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                throw new TimeoutException("pnputil " + arguments + " did not finish within " + timeoutMilliseconds / 1000 + " seconds.");
            }
            process.WaitForExit();
            return new PnpResult { Arguments = arguments, ExitCode = process.ExitCode, Output = output.ToString(), Error = error.ToString() };
        }
    }

    internal static string Quote(string value)
    {
        return "\"" + value.Replace("\"", "") + "\"";
    }

    // pnputil /enum-devices /instanceid <id> /drivers /ids  (read-only)
    internal static PnpDevice EnumerateDevice(string instanceId)
    {
        PnpResult result = Run("/enum-devices /instanceid " + Quote(instanceId) + " /drivers /ids");
        List<PnpDevice> devices = ParseDevices(result.Output);
        return devices.Count == 0 ? null : devices[0];
    }

    // pnputil /enum-devices /connected /ids  (read-only)
    internal static List<PnpDevice> EnumerateConnectedDevices()
    {
        return ParseDevices(Run("/enum-devices /connected /ids").Output);
    }

    // pnputil /enum-drivers  (read-only)
    internal static List<PnpPackage> EnumerateStore()
    {
        return ParseStore(Run("/enum-drivers").Output);
    }

    // The labels are pnputil's English output. On another display language the parsers
    // return empty lists and callers fall back to SetupAPI (DeviceProperties) for the facts.
    internal static List<PnpDevice> ParseDevices(string text)
    {
        var devices = new List<PnpDevice>();
        PnpDevice device = null;
        PnpMatchingDriver driver = null;
        List<string> list = null;
        foreach (string raw in text.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Length == 0)
            {
                driver = null;
                list = null;
                continue;
            }
            int indent = line.Length - line.TrimStart().Length;
            string key, value;
            if (!SplitKey(line, out key, out value))
            {
                if (list != null && indent >= 8)
                    list.Add(line.Trim());
                continue;
            }
            list = null;
            if (indent >= 4 && device != null)
            {
                if (key == "Driver Name")
                {
                    driver = new PnpMatchingDriver { DriverName = value };
                    device.MatchingDrivers.Add(driver);
                }
                else if (driver != null)
                {
                    if (key == "Original Name") driver.OriginalName = value;
                    else if (key == "Provider Name") driver.Provider = value;
                    else if (key == "Driver Version") driver.Version = value;
                    else if (key == "Matching Device ID") driver.MatchingDeviceId = value;
                    else if (key == "Driver Rank") driver.Rank = value;
                    else if (key == "Driver Status") driver.Status = value;
                }
                continue;
            }
            if (key == "Instance ID")
            {
                device = new PnpDevice { InstanceId = value };
                devices.Add(device);
                driver = null;
                continue;
            }
            if (device == null)
                continue;
            if (key == "Device Description") device.Description = value;
            else if (key == "Class Name") device.ClassName = value;
            else if (key == "Manufacturer Name") device.Manufacturer = value;
            else if (key == "Status") device.Status = value;
            else if (key == "Driver Name") device.DriverName = value;
            else if (key == "Hardware IDs") { list = device.HardwareIds; if (value.Length > 0) list.Add(value); }
            else if (key == "Compatible IDs") { list = device.CompatibleIds; if (value.Length > 0) list.Add(value); }
        }
        return devices;
    }

    internal static List<PnpPackage> ParseStore(string text)
    {
        var packages = new List<PnpPackage>();
        PnpPackage package = null;
        foreach (string raw in text.Replace("\r", "").Split('\n'))
        {
            string key, value;
            if (!SplitKey(raw.TrimEnd(), out key, out value))
                continue;
            if (key == "Published Name")
            {
                package = new PnpPackage { PublishedName = value };
                packages.Add(package);
            }
            else if (package != null)
            {
                if (key == "Original Name") package.OriginalName = value;
                else if (key == "Provider Name") package.Provider = value;
                else if (key == "Class Name") package.ClassName = value;
                else if (key == "Driver Version") package.Version = value;
                else if (key == "Signer Name") package.Signer = value;
            }
        }
        return packages;
    }

    private static bool SplitKey(string line, out string key, out string value)
    {
        key = value = null;
        Match match = KeyValue.Match(line);
        if (!match.Success)
            match = KeyNoColon.Match(line);      // "Class Name              HIDClass" inside matching-driver blocks
        if (!match.Success)
            return false;
        key = match.Groups["key"].Value.Trim();
        value = match.Groups["value"].Value.Trim();
        // Values such as "USB\VID_05AC&PID_0277" contain no ": " so the first regex is safe for them;
        // a key must be a short label of letters and spaces.
        return key.Length <= 24;
    }
}

// Language-neutral device facts through SetupAPI device properties.
internal sealed class DeviceProperties
{
    internal string InstanceId;
    internal string Description;
    internal string DriverInfPath;    // oemNN.inf or inbox name; null when no driver
    internal string DriverVersion;
    internal string DriverProvider;
    internal DateTime? DriverDate;
    internal uint ProblemCode;        // CM_PROB_*; 0 means none
    internal string[] HardwareIds = new string[0];
    internal bool Present;

    public override string ToString()
    {
        return Description + " [" + InstanceId + "] " + (DriverInfPath ?? "(no driver)") + " " + DriverProvider + " " + DriverVersion
            + (ProblemCode == 0 ? "" : " problem " + ProblemCode);
    }

    internal static DeviceProperties Read(string instanceId)
    {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == InvalidHandle)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
            if (!SetupDiOpenDeviceInfo(set, instanceId, IntPtr.Zero, 0, ref data))
            {
                int error = Marshal.GetLastWin32Error();
                // ERROR_NO_SUCH_DEVINST / ERROR_INVALID_DATA / ERROR_NOT_FOUND: no such instance
                if (error == unchecked((int)0xE000020B) || error == 13 || error == 1168)
                    return null;
                throw new Win32Exception(error);
            }
            return ReadFrom(set, ref data, instanceId);
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    // Every present device whose hardware IDs contain the given fragment (case-insensitive), e.g. "VID_05AC&PID_0277&MI_02".
    internal static List<DeviceProperties> FindPresent(string hardwareIdFragment)
    {
        var found = new List<DeviceProperties>();
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
        if (set == InvalidHandle)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                if (!SetupDiEnumDeviceInfo(set, index, ref data))
                    break;
                string[] ids = ReadStringList(set, ref data, DEVPKEY_Device_HardwareIds);
                bool match = false;
                foreach (string id in ids)
                    if (id.IndexOf(hardwareIdFragment, StringComparison.OrdinalIgnoreCase) >= 0) { match = true; break; }
                if (!match)
                    continue;
                var builder = new StringBuilder(512);
                uint required;
                if (!SetupDiGetDeviceInstanceId(set, ref data, builder, (uint)builder.Capacity, out required))
                    continue;
                found.Add(ReadFrom(set, ref data, builder.ToString()));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return found;
    }

    private static DeviceProperties ReadFrom(IntPtr set, ref SP_DEVINFO_DATA data, string instanceId)
    {
        var device = new DeviceProperties { InstanceId = instanceId };
        device.Description = ReadString(set, ref data, DEVPKEY_Device_DeviceDesc) ?? ReadString(set, ref data, DEVPKEY_NAME);
        device.DriverInfPath = ReadString(set, ref data, DEVPKEY_Device_DriverInfPath);
        device.DriverVersion = ReadString(set, ref data, DEVPKEY_Device_DriverVersion);
        device.DriverProvider = ReadString(set, ref data, DEVPKEY_Device_DriverProvider);
        device.DriverDate = ReadFileTime(set, ref data, DEVPKEY_Device_DriverDate);
        uint? problem = ReadUInt32(set, ref data, DEVPKEY_Device_ProblemCode);
        device.ProblemCode = problem ?? 0;
        device.HardwareIds = ReadStringList(set, ref data, DEVPKEY_Device_HardwareIds);
        uint status, problemCode;
        device.Present = CM_Get_DevNode_Status(out status, out problemCode, data.DevInst, 0) == 0;
        return device;
    }

    private static byte[] ReadRaw(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key, out uint type)
    {
        uint required;
        type = 0;
        SetupDiGetDeviceProperty(set, ref data, ref key, out type, null, 0, out required, 0);
        int error = Marshal.GetLastWin32Error();
        if (required == 0 || (error != 122 && error != 0))   // ERROR_INSUFFICIENT_BUFFER expected; ERROR_NOT_FOUND = property absent
            return null;
        var buffer = new byte[required];
        if (!SetupDiGetDeviceProperty(set, ref data, ref key, out type, buffer, required, out required, 0))
            return null;
        return buffer;
    }

    private static string ReadString(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        uint type;
        byte[] raw = ReadRaw(set, ref data, key, out type);
        if (raw == null || type != DEVPROP_TYPE_STRING)
            return null;
        return Encoding.Unicode.GetString(raw).TrimEnd('\0');
    }

    private static string[] ReadStringList(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        uint type;
        byte[] raw = ReadRaw(set, ref data, key, out type);
        if (raw == null || type != DEVPROP_TYPE_STRING_LIST)
            return new string[0];
        return Encoding.Unicode.GetString(raw).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    private static uint? ReadUInt32(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        uint type;
        byte[] raw = ReadRaw(set, ref data, key, out type);
        if (raw == null || raw.Length < 4 || (type != DEVPROP_TYPE_UINT32 && type != DEVPROP_TYPE_NTSTATUS && type != DEVPROP_TYPE_ERROR))
            return null;
        return BitConverter.ToUInt32(raw, 0);
    }

    private static DateTime? ReadFileTime(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        uint type;
        byte[] raw = ReadRaw(set, ref data, key, out type);
        if (raw == null || raw.Length < 8 || type != DEVPROP_TYPE_FILETIME)
            return null;
        return DateTime.FromFileTimeUtc(BitConverter.ToInt64(raw, 0));
    }

    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_ALLCLASSES = 0x04;
    private const uint DEVPROP_TYPE_UINT32 = 0x07;
    private const uint DEVPROP_TYPE_FILETIME = 0x10;
    private const uint DEVPROP_TYPE_STRING = 0x12;
    private const uint DEVPROP_TYPE_NTSTATUS = 0x1A;
    private const uint DEVPROP_TYPE_ERROR = 0x17;
    private const uint DEVPROP_TYPE_STRING_LIST = 0x12 | 0x2000;
    private static readonly IntPtr InvalidHandle = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    private static DEVPROPKEY Key(string guid, uint pid) { return new DEVPROPKEY { fmtid = new Guid(guid), pid = pid }; }
    private static readonly DEVPROPKEY DEVPKEY_NAME = Key("b725f130-47ef-101a-a5f1-02608c9eebac", 10);
    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 3);
    private static readonly DEVPROPKEY DEVPKEY_Device_ProblemCode = Key("4340a6c5-93fa-4706-972c-7b648008a5a7", 3);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverDate = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverVersion = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 3);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverInfPath = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 5);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverProvider = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 9);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr parent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfo(IntPtr set, string instanceId, IntPtr parent, uint flags, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder buffer, uint size, out uint required);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
}

// System Restore through WMI. Creating a point needs administrator rights.
internal static class RestorePoints
{
    private const int ApplicationInstall = 0;
    private const int BeginSystemChange = 100;

    internal sealed class Point
    {
        internal uint SequenceNumber;
        internal string Description;
        internal DateTime Created;
    }

    // Windows 8 and later skip a new point when one was created within the last 24 hours
    // (SystemRestorePointCreationFrequency, minutes; 0 removes the limit). CreateRestorePoint
    // still returns 0 in that case, so callers compare the list before and after.
    internal static int CreationFrequencyMinutes()
    {
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore"))
        {
            if (key == null) return 1440;
            object value = key.GetValue("SystemRestorePointCreationFrequency");
            return value is int ? (int)value : 1440;
        }
    }

    internal static bool ProtectionDisabledByPolicy()
    {
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore"))
        {
            if (key == null) return false;
            object value = key.GetValue("DisableSR");
            return value is int && (int)value != 0;
        }
    }

    internal static List<Point> List()
    {
        var points = new List<Point>();
        var scope = new ManagementScope(@"\\.\root\default");
        using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT SequenceNumber, Description, CreationTime FROM SystemRestore")))
        using (var rows = searcher.Get())
            foreach (ManagementObject row in rows)
                using (row)
                {
                    string time = Convert.ToString(row["CreationTime"]);
                    points.Add(new Point
                    {
                        SequenceNumber = Convert.ToUInt32(row["SequenceNumber"]),
                        Description = Convert.ToString(row["Description"]),
                        Created = ManagementDateTimeConverter.ToDateTime(time)
                    });
                }
        points.Sort((a, b) => a.SequenceNumber.CompareTo(b.SequenceNumber));
        return points;
    }

    // Returns the new point, or null when Windows accepted the call but created nothing (frequency rule).
    internal static Point Create(string description)
    {
        List<Point> before = List();
        var scope = new ManagementScope(@"\\.\root\default");
        using (var restore = new ManagementClass(scope, new ManagementPath("SystemRestore"), null))
        using (ManagementBaseObject input = restore.GetMethodParameters("CreateRestorePoint"))
        {
            input["Description"] = description;
            input["RestorePointType"] = ApplicationInstall;
            input["EventType"] = BeginSystemChange;
            using (ManagementBaseObject output = restore.InvokeMethod("CreateRestorePoint", input, null))
            {
                uint code = Convert.ToUInt32(output["ReturnValue"]);
                if (code != 0)
                    throw new Win32Exception((int)code, "Windows could not create a restore point (code " + code + ").");
            }
        }
        foreach (Point point in List())
        {
            bool existed = false;
            foreach (Point old in before)
                if (old.SequenceNumber == point.SequenceNumber) { existed = true; break; }
            if (!existed && String.Equals(point.Description, description, StringComparison.Ordinal))
                return point;
        }
        return null;
    }
}
