using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Website icons for Touch Bar website keys. Fetched once from the site itself (its page's
// <link rel="icon"> or /favicon.ico; no third-party icon service) and cached as PNG.
internal static class SiteIcons
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openbootcamp", "site-icons");
    private static readonly object Sync = new object();
    private static readonly Dictionary<string, Bitmap> Loaded = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTime> Failed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private const int MaxBytes = 512 * 1024;

    // Raised (on a worker thread) when a new icon becomes available.
    internal static event Action Changed;

    // "example.com" -> "https://example.com/"; null unless it is an http(s) address.
    internal static string Normalize(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return null;
        string text = value.Trim();
        if (text.IndexOf("://", StringComparison.Ordinal) < 0) text = "https://" + text;
        Uri uri;
        if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || String.IsNullOrEmpty(uri.Host))
            return null;
        return uri.AbsoluteUri;
    }

    internal static string Host(string url)
    {
        string normal = Normalize(url);
        if (normal == null) return null;
        string host = new Uri(normal).Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
    }

    // The icon for a site, or null while it is being fetched (or when the site has none).
    internal static Bitmap Get(string url)
    {
        string normal = Normalize(url);
        if (normal == null) return null;
        var uri = new Uri(normal);
        string key = uri.Authority.ToLowerInvariant();
        lock (Sync)
        {
            Bitmap icon;
            if (Loaded.TryGetValue(key, out icon))
            {
                if (icon != null) return icon;
                DateTime failed;
                if (Failed.TryGetValue(key, out failed) && DateTime.UtcNow - failed < TimeSpan.FromMinutes(5)) return null;
                Loaded.Remove(key);   // retry: maybe it was offline
            }
            if (!Pending.Add(key)) return null;
        }
        ThreadPool.QueueUserWorkItem(delegate { Load(key, uri); });
        return null;
    }

    // Draws a site's icon; false when it isn't available yet. Bitmaps are shared between the
    // Touch Bar thread and the editor, so drawing is serialized per bitmap.
    internal static bool Draw(Graphics g, string url, RectangleF r)
    {
        Bitmap icon = Get(url);
        if (icon == null) return false;
        lock (icon)
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, r);
        }
        return true;
    }

    private static void Load(string key, Uri site)
    {
        Bitmap icon = null;
        string file = Path.Combine(Folder, FileName(key));
        try
        {
            if (File.Exists(file))
                using (var stream = new MemoryStream(File.ReadAllBytes(file)))
                using (var decoded = new Bitmap(stream))
                    icon = new Bitmap(decoded);   // detached from the stream, which GDI+ may read lazily
        }
        catch (Exception) { }
        if (icon == null)
        {
            icon = Fetch(site);
            if (icon != null)
                try { Directory.CreateDirectory(Folder); icon.Save(file, ImageFormat.Png); }
                catch (Exception ex) { TouchBarLog.Write("Site icon cache: " + ex.Message); }
        }
        lock (Sync)
        {
            Loaded[key] = icon;
            if (icon == null) Failed[key] = DateTime.UtcNow; else Failed.Remove(key);
            Pending.Remove(key);
        }
        Action handler = Changed;
        if (icon != null && handler != null)
            try { handler(); } catch (Exception) { }
    }

    private static Bitmap Fetch(Uri site)
    {
        try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
        var root = new Uri(site.GetLeftPart(UriPartial.Authority) + "/");
        var candidates = new List<Uri>();
        try
        {
            // Icons declared by the page, biggest first ("apple-touch-icon" is usually 180 px).
            string html = Encoding.UTF8.GetString(Download(root) ?? new byte[0]);
            foreach (Match link in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string tag = link.Value;
                Match rel = Regex.Match(tag, "rel\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.IgnoreCase);
                Match href = Regex.Match(tag, "href\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
                if (!rel.Success || !href.Success || rel.Groups[1].Value.IndexOf("icon", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (href.Groups[1].Value.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;   // GDI+ can't draw SVG
                Uri target;
                if (Uri.TryCreate(root, WebUtility.HtmlDecode(href.Groups[1].Value), out target)
                    && (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp))
                {
                    if (rel.Groups[1].Value.IndexOf("apple-touch", StringComparison.OrdinalIgnoreCase) >= 0) candidates.Insert(0, target);
                    else candidates.Add(target);
                }
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Site icon page " + root.Host + ": " + ex.Message); }
        candidates.Add(new Uri(root, "/favicon.ico"));
        if (candidates.Count > 4) candidates.RemoveRange(3, candidates.Count - 4);   // first 3 declared + favicon.ico
        foreach (Uri candidate in candidates)
        {
            try
            {
                byte[] data = Download(candidate);
                Bitmap icon = data == null ? null : Decode(data);
                if (icon != null) return icon;
            }
            catch (Exception) { }
        }
        TouchBarLog.Write("No usable icon for " + root.Host);
        return null;
    }

    private static string FileName(string key)
    {
        using (var sha = System.Security.Cryptography.SHA1.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant() + ".png";
    }

    // Only public internet hosts: a layout from someone else must not make this PC probe the
    // local network (router pages, localhost services).
    private static bool PublicHost(Uri uri)
    {
        IPAddress checkedAddress;
        return PublicHost(uri, out checkedAddress);
    }

    private static bool PublicHost(Uri uri, out IPAddress checkedAddress)
    {
        checkedAddress = null;
        IPAddress[] addresses;
        try { addresses = Dns.GetHostAddresses(uri.DnsSafeHost); }
        catch (Exception) { return false; }
        if (addresses.Length == 0) return false;
        foreach (IPAddress a in addresses)
        {
            IPAddress ip = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return false;
            byte[] b = ip.GetAddressBytes();
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                && (b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)))
                return false;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && (b[0] & 0xFE) == 0xFC) return false;   // fc00::/7
        }
        checkedAddress = addresses[0];
        return true;
    }

    // At most 3 redirects (each re-checked), 10 s in total, 512 KB.
    private static byte[] Download(Uri uri)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int hop = 0; hop < 4; hop++)
        {
            IPAddress address;
            if ((uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || !PublicHost(uri, out address)) return null;
            HttpWebRequest request;
            if (uri.Scheme == Uri.UriSchemeHttp)
            {
                // Plain HTTP: connect to the address just checked, so a second DNS answer (rebinding)
                // can't point the request at the local network. HTTPS is covered by the certificate,
                // which a local device can't present for a public name.
                var direct = new UriBuilder(uri) { Host = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + address + "]" : address.ToString() };
                request = (HttpWebRequest)WebRequest.Create(direct.Uri);
                request.Host = uri.Authority;
                request.Proxy = null;
            }
            else request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 6000;
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) openbootcamp";
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex) { response = ex.Response as HttpWebResponse; if (response == null) throw; }
            using (response)
            {
                int code = (int)response.StatusCode;
                if (code >= 300 && code < 400)
                {
                    Uri next;
                    string location = response.Headers["Location"];
                    if (location == null || !Uri.TryCreate(uri, location, out next)) return null;
                    uri = next;
                    continue;
                }
                if (code != 200) return null;
                using (Stream stream = response.GetResponseStream())
                using (var buffer = new MemoryStream())
                {
                    var chunk = new byte[16384];
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        buffer.Write(chunk, 0, read);
                        if (buffer.Length > MaxBytes || clock.ElapsedMilliseconds > 10000) { request.Abort(); return null; }
                    }
                    return buffer.ToArray();
                }
            }
        }
        return null;
    }

    // PNG/JPEG/GIF/BMP or ICO (largest frame), scaled to 64 px.
    private static Bitmap Decode(byte[] data)
    {
        Image source = null;
        try
        {
            if (data.Length > 4 && data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0)
                using (var s = new MemoryStream(data))
                using (var ico = new Icon(s, 256, 256))
                    source = ico.ToBitmap();
            else
                using (var s = new MemoryStream(data))
                using (var img = Image.FromStream(s))
                    source = new Bitmap(img);
            if (source.Width < 8 || source.Height < 8) return null;
            var result = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, 0, 0, 64, 64);
            }
            return result;
        }
        catch (Exception) { return null; }
        finally { if (source != null) source.Dispose(); }
    }
}
