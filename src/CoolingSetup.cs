using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

internal static class CoolingSetup
{
    private const string ArchiveHash = "09698897CE19B92F1043A2E322CFCF0B1FE823E0B576971B178A65244FB0AF9D";
    private const string InstallerHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    private const string ArchiveUrl = "https://github.com/namazso/PawnIO.Modules/releases/download/0.2.12/release_0_2_12.zip";
    private const string InstallerUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    internal static readonly string Cache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "Cooling");

    internal static void Prepare(Action<string> progress)
    {
        // The Macs Fan Control SMC driver does everything without PawnIO; older Macs can only use it.
        if (MfcSmc.Available()) return;
        if (!MacModels.Current.T2)
            throw new InvalidOperationException("Fan control on this Mac needs the Apple SMC driver from Macs Fan Control. Run the openbootcamp installer and keep \"Install the fan control driver\" ticked.");
        if (CoolingHardware.FindModule() == null)
        {
            progress("Downloading and verifying the Apple T2 module…");
            SaveModule(DownloadPinned(ArchiveUrl, "release_0_2_12.zip", ArchiveHash, "PawnIO.Modules archive"), Cache);
        }

        if (CoolingHardware.DriverMissing())
        {
            progress("Opening the official PawnIO installer. Follow its prompts.");
            InstallDriver();
        }
    }

    internal static void SaveModule(byte[] archive, string destination)
    {
        Verify(archive, ArchiveHash, "PawnIO.Modules archive");
        byte[] module;
        using (var stream = new MemoryStream(archive, false))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        using (var input = zip.GetEntry("AppleT2Smc.bin").Open())
        using (var output = new MemoryStream())
        {
            input.CopyTo(output);
            module = output.ToArray();
        }
        CoolingHardware.CheckModule(module);
        Directory.CreateDirectory(destination);
        string path = Path.Combine(destination, "AppleT2Smc.bin");
        string staging = Path.Combine(destination, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(staging, module);
            if (File.Exists(path))
                File.Replace(staging, path, null);
            else
                File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    private static void InstallDriver()
    {
        byte[] installer = Download(InstallerUrl);
        Verify(installer, InstallerHash, "PawnIO installer");
        string folder = Path.Combine(Cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "PawnIO_setup.exe");
        try
        {
            File.WriteAllBytes(path, installer);
            // Hold the file open without write/delete sharing and re-check it, so nothing can swap it
            // between the check and the elevated launch.
            using (var pin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var copy = new byte[pin.Length];
                int read = 0;
                while (read < copy.Length) { int n = pin.Read(copy, read, copy.Length - read); if (n <= 0) break; read += n; }
                Verify(copy, InstallerHash, "PawnIO installer");
            using (var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = folder
            }))
            {
                if (process == null)
                    throw new InvalidOperationException("Windows did not launch the PawnIO installer.");
                process.WaitForExit();
                if (process.ExitCode == 3010 || process.ExitCode == 1641)
                    throw new InvalidOperationException("Restart Windows to finish setting up PawnIO.");
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("PawnIO setup exited with code " + process.ExitCode + ".");
            }
            }
            if (CoolingHardware.DriverMissing())
                throw new InvalidOperationException("PawnIO is unavailable after setup. Restart Windows and retry.");
        }
        finally
        {
            try { File.Delete(path); Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Fallback copies of pinned third-party files (github.com/jorgechavezxyz/openbootcamp-mirror),
    // used only when the official download fails or doesn't match. Same checksum either way.
    internal const string Mirror = "https://github.com/jorgechavezxyz/openbootcamp-mirror/releases/download/pinned/";

    // Official source first, then the mirror; returns only data matching the pinned SHA-256.
    internal static byte[] DownloadPinned(string url, string mirrorName, string expected, string description)
    {
        Exception first;
        try
        {
            byte[] data = Download(url);
            Verify(data, expected, description);
            return data;
        }
        catch (Exception ex) { first = ex; }
        try
        {
            byte[] data = Download(Mirror + mirrorName);
            Verify(data, expected, description);
            return data;
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Couldn't download the " + description + " (" + first.Message.TrimEnd('.') + "; mirror: " + ex.Message.TrimEnd('.') + ").", ex);
        }
    }

    internal static byte[] Download(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Timeout = 30000;
        request.ReadWriteTimeout = 30000;
        using (var response = request.GetResponse())
        using (var input = response.GetResponseStream())
        using (var output = new MemoryStream())
        {
            var buffer = new byte[8192];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (output.Length + count > 16 * 1024 * 1024)
                    throw new InvalidDataException("The driver dependency download was larger than expected.");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
    }

    internal static void Verify(byte[] data, string expected, string description)
    {
        using (var sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "") != expected)
                throw new InvalidDataException(description + " did not match the official checksum.");
    }
}
