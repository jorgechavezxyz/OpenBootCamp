using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Update check: once quietly at startup (notification only) and when the user presses "Check for updates". Reads the latest
// release from GitHub's public API; sends nothing about this PC beyond a normal HTTPS request.
internal static class UpdateCheck
{
    internal const string ReleasesPage = "https://github.com/jorgechavezxyz/OpenBootCamp/releases/latest";
    // The release list, not /releases/latest: that one skips pre-releases, and ours are marked pre-release.
    private const string Api = "https://api.github.com/repos/jorgechavezxyz/OpenBootCamp/releases?per_page=20";

    internal sealed class Result
    {
        internal Version Latest;   // null when the check failed
        internal string Page = ReleasesPage;
        internal string Error;
        internal string SetupUrl, SetupSha256;   // the release's installer, when it lists one with a checksum
        internal bool Newer { get { return Latest != null && Latest > Current; } }
    }

    internal static Version Current
    {
        get
        {
            Version v = typeof(UpdateCheck).Assembly.GetName().Version;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    // Blocking; call from a background thread.
    internal static Result Run()
    {
        var result = new Result();
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(Api);
            request.UserAgent = "openbootcamp-update-check";
            request.Accept = "application/vnd.github+json";
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            string json;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
                json = reader.ReadToEnd();
            Parse(json, result);
        }
        catch (WebException ex)
        {
            var http = ex.Response as HttpWebResponse;
            result.Error = http != null && http.StatusCode == HttpStatusCode.NotFound ? "No releases are published yet."
                : http != null && (int)http.StatusCode == 403 ? "GitHub is limiting requests right now. Try again in a few minutes."
                : "Couldn't reach GitHub. Check your internet connection.";
        }
        catch (Exception ex) { result.Error = "The update check failed: " + ex.Message; }
        return result;
    }

    // The newest release in GitHub's release list, and its installer and SHA-256 if published.
    internal static void Parse(string json, Result result)
    {
        // Newest published (non-draft) version among the listed releases.
        foreach (Match tag in Regex.Matches(json, "\"tag_name\"\\s*:\\s*\"v?([0-9]+(?:\\.[0-9]+){1,3})\""))
        {
            Version v;
            if (!Version.TryParse(tag.Groups[1].Value, out v)) continue;
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            if (result.Latest == null || v > result.Latest) result.Latest = v;
        }
        if (result.Latest == null) { result.Error = "No releases are published yet."; return; }
        string ver = result.Latest.ToString(3);
        result.Page = "https://github.com/jorgechavezxyz/OpenBootCamp/releases/tag/v" + ver;
        // The installer asset and the SHA-256 GitHub records for it.
        string name = Regex.Escape("openbootcamp-setup-" + ver + ".exe");
        Match asset = Regex.Match(json, "\"name\"\\s*:\\s*\"" + name + "\"(?:(?!\"name\"\\s*:\\s*\"openbootcamp-setup)[\\s\\S])*?\"digest\"\\s*:\\s*\"sha256:([0-9a-f]{64})\"");
        if (asset.Success)
        {
            result.SetupSha256 = asset.Groups[1].Value;
            result.SetupUrl = "https://github.com/jorgechavezxyz/OpenBootCamp/releases/download/v" + ver + "/openbootcamp-setup-" + ver + ".exe";
        }
    }

    // Downloads the installer to a fresh temp folder and checks its SHA-256. Blocking.
    // Returns the file path; throws with a readable message on failure.
    internal static string Download(Result r, Action<int> progress)
    {
        if (r == null || r.SetupUrl == null || String.IsNullOrEmpty(r.SetupSha256))
            throw new InvalidDataException("There is no published checksum for this installer, so it won't be downloaded.");
        // Earlier downloads: the installer has run by now (or was abandoned).
        foreach (string old in Directory.GetDirectories(Path.GetTempPath(), "openbootcamp-update-*"))
            try { if (Directory.GetCreationTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(old, true); } catch (Exception) { }
        string folder = Path.Combine(Path.GetTempPath(), "openbootcamp-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { return Fetch(r, progress, folder); }
        catch { try { Directory.Delete(folder, true); } catch (Exception) { } throw; }
    }

    private static string Fetch(Result r, Action<int> progress, string folder)
    {
        string file = Path.Combine(folder, Path.GetFileName(new Uri(r.SetupUrl).LocalPath));
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(r.SetupUrl);
        request.UserAgent = "openbootcamp-update-check";
        request.Timeout = 30000;
        request.ReadWriteTimeout = 30000;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (Stream input = response.GetResponseStream())
        using (var output = File.Create(file))
        {
            long total = response.ContentLength, done = 0;
            var buffer = new byte[81920];
            int n, last = -1;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, n);
                done += n;
                int pct = total > 0 ? (int)(done * 100 / total) : -1;
                if (pct != last && progress != null) { last = pct; progress(pct); }
            }
        }
        string actual;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(file))
            actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        if (!String.Equals(actual, r.SetupSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The downloaded installer doesn't match the checksum GitHub published, so it was deleted.");
        }
        return file;
    }
}
