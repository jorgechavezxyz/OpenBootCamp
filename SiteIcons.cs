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
        string key = uri.Host.ToLowerInvariant();
        lock (Sync)
        {
            Bitmap icon;
            if (Loaded.TryGetValue(key, out icon)) return icon;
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
        string file = Path.Combine(Folder, key + ".png");
        try
        {
            if (File.Exists(file))
                using (var stream = new MemoryStream(File.ReadAllBytes(file)))
                    icon = new Bitmap(stream);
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
            Loaded[key] = icon;   // null is remembered too, so a site without an icon isn't re-fetched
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

    private static byte[] Download(Uri uri)
    {
        var request = (HttpWebRequest)WebRequest.Create(uri);
        request.Timeout = request.ReadWriteTimeout = 6000;
        request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) openbootcamp";
        request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (Stream stream = response.GetResponseStream())
        using (var buffer = new MemoryStream())
        {
            var chunk = new byte[16384];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBytes) return null;
            }
            return buffer.ToArray();
        }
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
