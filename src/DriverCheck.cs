using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

// Tools → Drivers: which of this Mac's parts have a working driver, and how it compares with the one
// in Apple's Boot Camp package for the model. Apple has no driver catalog like other laptop makers,
// so drivers\apple-drivers.json (built by tools\Build-DriverManifests.ps1 from Apple's packages)
// lists each package's drivers with their versions and hardware IDs. Setup puts it in the app's tools
// folder, where the driver installer reads it too.
//
// The Boot Camp package is a floor, not "the latest": Windows Update often brings newer Apple drivers
// (6.1.8xxx vs Boot Camp's 6.1.7000). Newer is fine; older than Boot Camp, Windows' generic driver
// where Apple has one, or no working driver at all is worth knowing.
internal static class DriverCheck
{
    internal enum State { Ok = 1, Attention = 0, Broken = 2, Info = 3 }   // CheckList colours

    internal sealed class Device
    {
        internal string Id, Name, Class, Provider, Version;
        internal string[] HardwareIds = new string[0];
        internal int Problem;   // Device Manager problem code, 0 = working
        internal int Specific = -1;   // how many of HardwareIds are hardware IDs (the rest compatible IDs); -1 = all
    }

    internal sealed class Driver
    {
        internal string Inf, Folder, Class, Version;
        internal string[] Ids = new string[0];
    }

    internal sealed class Package
    {
        internal string Id, Date;
        internal List<Driver> Drivers = new List<Driver>();
    }

    internal sealed class Row
    {
        internal State State;
        internal string Part, Name, Detail;
        internal int Count = 1;
        internal List<string> DeviceIds = new List<string>();   // the devices this row stands for
        internal string[] Cells() { return new[] { ((int)State).ToString(), Part, (Count > 1 ? Count + " × " : "") + Name + "  ·  " + Detail }; }
    }

    // ── Apple's driver list (tools\apple-drivers.json beside the app) ──

    private static Dictionary<string, object> manifest;

    private static Dictionary<string, object> Manifest()
    {
        if (manifest != null) return manifest;
        try
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\apple-drivers.json");
            if (!File.Exists(file)) return null;
            manifest = Parse(File.ReadAllText(file, Encoding.UTF8));
        }
        catch (Exception) { manifest = null; }
        return manifest;
    }

    internal static Dictionary<string, object> Parse(string json)
    {
        return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Deserialize<Dictionary<string, object>>(json);
    }

    // The package Apple lists for this model, or null when the model isn't in the list yet.
    internal static Package ForModel(string model, Dictionary<string, object> data = null)
    {
        data = data ?? Manifest();
        if (data == null || model == null) return null;
        var models = data["models"] as Dictionary<string, object>;
        var packages = data["packages"] as Dictionary<string, object>;
        object id, raw;
        if (models == null || packages == null || !models.TryGetValue(model, out id) || !packages.TryGetValue(id as string ?? "", out raw)) return null;
        var p = raw as Dictionary<string, object>;
        var result = new Package { Id = (string)id, Date = p.ContainsKey("date") ? p["date"] as string : "" };
        foreach (object o in (System.Collections.ArrayList)p["drivers"])
        {
            var d = (Dictionary<string, object>)o;
            var ids = new List<string>();
            foreach (object x in (System.Collections.ArrayList)d["ids"]) ids.Add(((string)x).ToUpperInvariant());
            result.Drivers.Add(new Driver { Inf = d["inf"] as string, Folder = d["folder"] as string, Class = d["class"] as string, Version = d["version"] as string, Ids = ids.ToArray() });
        }
        return result;
    }

    // ── What is installed ──

    internal static List<Device> Installed()
    {
        var signed = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
        using (var q = new ManagementObjectSearcher("SELECT DeviceID, DriverVersion, DriverProviderName FROM Win32_PnPSignedDriver"))
            foreach (ManagementBaseObject o in q.Get())
            {
                string id = o["DeviceID"] as string;
                if (id != null) signed[id] = o;
            }
        var list = new List<Device>();
        using (var q = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, HardwareID, CompatibleID, ConfigManagerErrorCode, Present FROM Win32_PnPEntity"))
            foreach (ManagementBaseObject o in q.Get())
            {
                if (o["Present"] is bool && !(bool)o["Present"]) continue;
                var ids = new List<string>();
                if (o["HardwareID"] is string[]) ids.AddRange((string[])o["HardwareID"]);
                int specific = ids.Count;
                if (o["CompatibleID"] is string[]) ids.AddRange((string[])o["CompatibleID"]);
                if (ids.Count == 0) continue;
                var d = new Device
                {
                    Id = o["DeviceID"] as string, Name = (o["Name"] as string) ?? "Unknown device", Class = o["PNPClass"] as string,
                    HardwareIds = ids.ToArray(), Specific = specific, Problem = o["ConfigManagerErrorCode"] == null ? 0 : Convert.ToInt32(o["ConfigManagerErrorCode"]),
                };
                ManagementBaseObject s;
                if (d.Id != null && signed.TryGetValue(d.Id, out s)) { d.Provider = s["DriverProviderName"] as string; d.Version = s["DriverVersion"] as string; }
                list.Add(d);
            }
        return list;
    }

    // ── Comparison ──

    // The part of the Mac a Boot Camp driver folder belongs to.
    internal static string Part(string folder, string deviceClass)
    {
        string f = (folder ?? "").ToLowerInvariant();
        if (f.Contains("wireless") || f.Contains("wlan") || f.Contains("atheros") || f.Contains("netathr") || f.Contains("bcmwl")) return "Wi-Fi";
        if (f.Contains("marvell") || f.Contains("yk6")) return "Ethernet";
        if (f.Contains("bluetooth") || f.Contains("uhe")) return "Bluetooth";
        if (f.Contains("trackpad") || f.Contains("multitouch")) return "Trackpad";
        if (f.Contains("keyboard") && !f.Contains("wireless")) return "Keyboard";
        if (f.Contains("dfr")) return "Touch Bar";
        if (f.Contains("camera") || f.Contains("isight")) return "Camera";
        if (f.Contains("audio") || f.Contains("dolby") || f.Contains("dax3") || f.Contains("apo") || f.Contains("cirrus") || f.Contains("realtek") || f.Contains("hdmi") || f.Contains("wt64a")) return "Audio";
        if (f.Contains("graphics") || f.Contains("display") || f.Contains("nvidia") || f.Contains("amd") || f.Contains("wt6a")) return "Graphics";
        if (f.Contains("ethernet") || f.Contains("aquantia") || f.Contains("asix") || f.Contains("comcontroller")) return "Ethernet";
        if (f.Contains("ssd") || f.Contains("ahci") || f.Contains("nvme")) return "Storage";
        if (f.Contains("cardreader")) return "Card reader";
        if (f.Contains("mei") || f.Contains("serialio") || f.Contains("sst") || f.Contains("chipset") || f.Contains("thunderbolt")) return "Intel chipset";
        if (f.StartsWith("apple") || f.Contains("keymanager") || f.Contains("hal")) return "Apple system";
        // Older packages name folders by version or OS ("10.22", "All", "WIN7"): fall back on the
        // driver's Windows class, so the page never shows raw class names like "hdc" or "MEDIA".
        switch ((deviceClass ?? "").ToLowerInvariant())
        {
            case "": return "Other";
            case "net": return "Network";
            case "media": return "Audio";
            case "display": return "Graphics";
            case "hdc": case "scsiadapter": return "Storage";
            case "sdhost": return "Card reader";
            case "bluetooth": return "Bluetooth";
            case "camera": case "image": return "Camera";
            case "keyboard": return "Keyboard";
            case "mouse": return "Trackpad";
            case "system": case "usb": case "usbfunctioncontroller": case "ports": case "sensor": return "Intel chipset";
            case "apple system": return "Apple system";
            default: return deviceClass;
        }
    }

    // A device no Apple driver matches: a readable class name, without guessing it is Intel's chipset.
    internal static string UnmatchedPart(string deviceClass)
    {
        string p = Part("", deviceClass);
        return p == "Intel chipset" ? "System" : p;
    }

    // An ID that names the maker (PCI vendor, USB vendor), not just a device class.
    internal static bool NamesVendor(string id)
    {
        string u = (id ?? "").ToUpperInvariant();
        return u.Contains("VEN_") || u.Contains("VID_");
    }

    internal static Version ParseVersion(string s)
    {
        Version v;
        return s != null && Version.TryParse(s.Trim(), out v) ? v : null;
    }

    // touchBarOwn: openbootcamp drives the Touch Bar itself (Apple's DFR driver replaced on purpose).
    internal static List<Row> Compare(List<Device> devices, Package package, bool touchBarOwn)
    {
        var byId = new Dictionary<string, Driver>();
        if (package != null)
            foreach (Driver d in package.Drivers)
                foreach (string id in d.Ids)
                    if (!byId.ContainsKey(id)) byId[id] = d;

        var rows = new List<Row>();
        foreach (Device dev in devices)
        {
            Driver hit = null;
            int at = 0;
            for (; at < dev.HardwareIds.Length; at++)
                if (dev.HardwareIds[at] != null && byId.TryGetValue(dev.HardwareIds[at].ToUpperInvariant(), out hit)) break;
            // A class-only compatible ID (like "USB\Class_0E") says the device is of a kind Apple has a
            // driver for, not that Apple's driver is meant for it: then Windows' own driver is fine.
            // (PCI devices list their plain vendor and device ID as a compatible ID: that one counts.)
            bool specificHit = hit != null && (dev.Specific < 0 || at < dev.Specific || NamesVendor(dev.HardwareIds[at]));
            bool apple = String.Equals(dev.Provider, "Apple", StringComparison.OrdinalIgnoreCase) || String.Equals(dev.Provider, "Apple Inc.", StringComparison.OrdinalIgnoreCase);
            // Not one of Apple's parts (Apple's own drivers from Windows Update are listed even when the
            // Boot Camp package knows them under other hardware IDs).
            if (hit == null && dev.Problem == 0 && !apple) continue;

            string part = hit != null ? Part(hit.Folder + " " + hit.Inf, dev.Class) : apple ? Part(dev.Name, "Apple system") : UnmatchedPart(dev.Class);
            string installed = (dev.Provider ?? "No provider") + " " + (dev.Version ?? "");
            var row = new Row { Part = part, Name = dev.Name };
            if (dev.Id != null) row.DeviceIds.Add(dev.Id);
            if (dev.Problem != 0)
            {
                row.State = State.Broken;
                row.Detail = "not working (code " + dev.Problem + ")" + (hit != null ? " · Apple's driver: " + hit.Inf
                    : package != null ? " · not in Apple's package, Windows Update may have it" : "");
            }
            else if (hit == null)
            {
                row.State = State.Ok;
                row.Detail = installed.Trim();
            }
            else if (String.Equals(dev.Provider, "Microsoft", StringComparison.OrdinalIgnoreCase) && specificHit)
            {
                if (part == "Touch Bar" && touchBarOwn) { row.State = State.Info; row.Detail = "driven by openbootcamp's Touch Bar"; }
                else { row.State = State.Attention; row.Detail = "Windows' generic driver · Apple's package has " + hit.Version; }
            }
            else if (!specificHit)
            {
                row.State = State.Ok;
                row.Detail = installed.Trim();
            }
            else
            {
                Version have = ParseVersion(dev.Version), apples = ParseVersion(hit.Version);
                int cmp = have != null && apples != null ? have.CompareTo(apples) : 0;
                row.State = cmp < 0 ? State.Attention : State.Ok;
                row.Detail = installed.Trim() + (cmp < 0 ? " · older than Boot Camp's " + hit.Version
                    : cmp > 0 ? " · newer than Boot Camp" : " · Boot Camp version");
            }
            // One row for identical devices (Apple's null driver alone covers several "System Device"s).
            Row same = rows.Find(r => r.Part == row.Part && r.Name == row.Name && r.Detail == row.Detail);
            if (same != null) { same.Count++; same.DeviceIds.AddRange(row.DeviceIds); } else rows.Add(row);
        }
        // Problems first, then by part.
        rows.Sort((a, b) =>
        {
            int ra = a.State == State.Broken ? 0 : a.State == State.Attention ? 1 : 2, rb = b.State == State.Broken ? 0 : b.State == State.Attention ? 1 : 2;
            return ra != rb ? ra.CompareTo(rb) : String.Compare(a.Part + a.Name, b.Part + b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return rows;
    }
}
