using System;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class TrackpadPackage
{
    private const string Identifier = @"USB\VID_05AC&PID_0277&MI_02\";
    private const string ReleaseUrl = "https://github.com/imbushuo/mac-precision-touchpad/releases/download/2105-3979/Drivers-amd64-ReleaseMSSigned.zip";
    private const string ReleaseHash = "CEA0449AA773DBBB70ABDFC787BE99335DABBD2719588CEBBB8806F397B4FAD2";

    internal string Report { get; private set; }
    internal string Inf { get; private set; }

    internal static TrackpadPackage Detect()
    {
        const string filter = " WHERE DeviceID LIKE 'USB%VID_05AC&PID_0277&MI_02%'";
        using (var devices = new ManagementObjectSearcher("SELECT DeviceID, Name, ConfigManagerErrorCode FROM Win32_PnPEntity" + filter + " AND Present = TRUE"))
        using (var rows = devices.Get())
        {
            foreach (ManagementObject device in rows)
                using (device)
                {
                    string id = Convert.ToString(device["DeviceID"]);
                    if (!id.StartsWith(Identifier, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var current = new TrackpadPackage
                    {
                        Report = Convert.ToString(device["Name"]) + Environment.NewLine + id
                            + Environment.NewLine + "Device error code: " + (device["ConfigManagerErrorCode"] ?? "Unavailable")
                    };
                    using (var drivers = new ManagementObjectSearcher("SELECT DeviceID, DriverProviderName, DriverVersion, InfName FROM Win32_PnPSignedDriver" + filter))
                    using (var driverRows = drivers.Get())
                        foreach (ManagementObject driver in driverRows)
                            using (driver)
                            {
                                if (!String.Equals(id, Convert.ToString(driver["DeviceID"]), StringComparison.OrdinalIgnoreCase))
                                    continue;
                                current.Inf = Convert.ToString(driver["InfName"]);
                                current.Report += Environment.NewLine + driver["DriverProviderName"] + " "
                                    + driver["DriverVersion"] + " · " + current.Inf;
                                break;
                            }
                    return current;
                }
        }
        return null;
    }

    internal static void SaveCandidate(string path)
    {
        byte[] data = CoolingSetup.DownloadPinned(ReleaseUrl, "Drivers-amd64-ReleaseMSSigned.zip", ReleaseHash, "Microsoft-signed Precision Touchpad archive");
        Save(path, temp => File.WriteAllBytes(temp, data));
    }

    internal void BackUp(string path)
    {
        if (String.IsNullOrWhiteSpace(Inf) || !String.Equals(Inf, Path.GetFileName(Inf), StringComparison.Ordinal))
            throw new InvalidOperationException("The currently bound driver INF is unavailable.");

        var resolved = new StringBuilder(1024);
        uint required;
        if (!SetupGetInfDriverStoreLocation(Inf, IntPtr.Zero, null, resolved, (uint)resolved.Capacity, out required))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        string file = Path.GetFullPath(resolved.ToString());
        string directory = Path.GetDirectoryName(file);
        string store = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository") + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(store, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The installed package path is outside the Windows driver store.");

        Save(path, temp => ZipFile.CreateFromDirectory(directory, temp, CompressionLevel.Optimal, true));
    }

    private static void Save(string path, Action<string> write)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temporary);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupGetInfDriverStoreLocation(string fileName, IntPtr platform,
        string locale, StringBuilder buffer, uint size, out uint required);
}
