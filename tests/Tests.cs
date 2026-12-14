using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Text;

// Automated tests for openbootcamp's logic that runs without Mac hardware: firmware boot data,
// update parsing, temperature units, report redaction, Touch Bar layout and frames, model data.
// Built with the app's sources by tests\RunTests.cmd; exit code = number of failures.
internal static class OpenBootCampTests
{
    private static int passed, failed;

    private static void Check(bool ok, string name)
    {
        if (ok) passed++;
        else { failed++; Console.WriteLine("FAIL  " + name); }
    }

    private static void Equal<T>(T expected, T actual, string name)
    {
        bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
        if (!ok) Console.WriteLine("      expected <" + expected + "> got <" + actual + ">");
        Check(ok, name);
    }

    private static void ThrottleStop()
    {
        string on = ThrottleStopAddon.BuildIni(false, @"C:\x\Logs"), off = ThrottleStopAddon.BuildIni(true, @"C:\x\Logs");
        Check(on.Contains("Options1=0x00302120\r\n"), "default: Turn On added, BD PROCHOT kept on");
        Check(off.Contains("Options1=0x00302100\r\n"), "BD PROCHOT off clears only bit 0x20");
        Check(on.Contains("Options2=0x00300120\r\n") && on.Contains("Profile=0\r\n"), "other profiles untouched, profile 1 active");
        Check(on.Contains("SSTEPP=0\r\n") && on.Contains("BatteryMonitoring=0\r\n") && !on.Contains("PowerLimit"), "EPP, battery switching and power limits stay off");
        Check(on.Contains("LogFileDirectory=C:\\x\\Logs\r\n"), "log folder written");
        Check(ThrottleStopAddon.Identify(Encoding.ASCII.GetBytes("not throttlestop")) == null, "wrong file refused");
        Check(ThrottleStopAddon.Identify((byte[])null) == null && ThrottleStopAddon.ExtractExe(new byte[10]) == null, "empty or unknown refused");
    }

    // The Wi-Fi adapter id from ProgramData goes to pnputil as SYSTEM: anything that isn't a plain
    // PCI device id (quotes, spaces, extra switches, other buses) is refused before the registry.
    private static void WifiAdapterIds()
    {
        string svc;
        Check(!WifiRecovery.IsKnownNetDevice("PCI\\VEN_14E4&DEV_4464\\1\" /delete-driver oem1.inf \"", out svc), "argument injection refused");
        Check(!WifiRecovery.IsKnownNetDevice("PCI\\VEN_14E4&DEV_4464\\a b", out svc), "spaces refused");
        Check(!WifiRecovery.IsKnownNetDevice("USB\\VID_05AC&PID_8233\\0", out svc), "non-PCI refused");
        Check(!WifiRecovery.IsKnownNetDevice("PCI\\..\\..\\Something", out svc), "path climbing refused");
        Check(!WifiRecovery.IsKnownNetDevice("", out svc), "empty refused");
        // Well-formed but absent from the registry: still refused.
        Check(!WifiRecovery.IsKnownNetDevice("PCI\\VEN_FFFF&DEV_FFFF&SUBSYS_00000000&REV_00\\4&0&0&00E0", out svc), "unknown device refused");
    }

    private static DriverCheck.Device Dev(string name, string provider, string version, int problem, params string[] ids)
    {
        return new DriverCheck.Device { Id = name, Name = name, Provider = provider, Version = version, Problem = problem, HardwareIds = ids };
    }

    private static DriverCheck.Row RowFor(System.Collections.Generic.List<DriverCheck.Row> rows, string name)
    {
        return rows.Find(r => r.Name == name);
    }

    // Tools → Drivers: installed drivers against Apple's Boot Camp package.
    private static void Drivers()
    {
        var pkg = new DriverCheck.Package { Id = "041-00000", Date = "2019-10-09" };
        pkg.Drivers.Add(new DriverCheck.Driver { Inf = "AppleAudio.inf", Folder = "AppleAudio", Class = "MEDIA", Version = "6.1.7000.0", Ids = new[] { @"HDAUDIO\FUNC_01&VEN_106B&DEV_1880" } });
        pkg.Drivers.Add(new DriverCheck.Driver { Inf = "bcmwdidhdpcie.inf", Folder = "BroadcomWirelessUDM64", Class = "Net", Version = "100.10.200.18", Ids = new[] { @"PCI\VEN_14E4&DEV_4464" } });
        pkg.Drivers.Add(new DriverCheck.Driver { Inf = "AppleDFR.inf", Folder = "AppleDFR", Class = "HIDClass", Version = "6.1.7000.0", Ids = new[] { @"USB\VID_05AC&PID_8302" } });
        pkg.Drivers.Add(new DriverCheck.Driver { Inf = "AppleNull64.inf", Folder = "AppleNullDriver", Class = "System", Version = "6.1.7000.1", Ids = new[] { @"ACPI\APP0001" } });
        pkg.Drivers.Add(new DriverCheck.Driver { Inf = "AppleCamera64.inf", Folder = "AppleCamera", Class = "Image", Version = "6.1.6500.0", Ids = new[] { @"USB\VID_05AC&PID_8514" } });
        var devices = new System.Collections.Generic.List<DriverCheck.Device>
        {
            Dev("Apple Audio Device", "Apple Inc.", "6.1.8100.4", 0, @"HDAUDIO\FUNC_01&VEN_106B&DEV_1880&SUBSYS_106B0F00", @"HDAUDIO\FUNC_01&VEN_106B&DEV_1880"),
            Dev("Broadcom Wi-Fi", "Broadcom", "100.10.100.1", 0, @"PCI\VEN_14E4&DEV_4464&SUBSYS_0000", @"PCI\VEN_14E4&DEV_4464"),
            Dev("USB Composite Device", "Microsoft", "10.0.26100.1", 0, @"USB\VID_05AC&PID_8302&REV_0001", @"USB\VID_05AC&PID_8302"),
            Dev("System Device", "Apple Inc.", "6.1.8100.0", 0, @"ACPI\APP0001"),
            Dev("System Device", "Apple Inc.", "6.1.8100.0", 0, @"ACPI\APP0001"),
            Dev("Camera", null, null, 28, @"USB\VID_05AC&PID_8514&MI_00", @"USB\VID_05AC&PID_8514"),
            Dev("Mystery", null, null, 28, @"PCI\VEN_1234&DEV_0001"),
            Dev("Apple USB Precision Trackpad", "Apple", "6.1.8000.6", 0, @"USB\VID_05AC&PID_0277&MI_00"),
            Dev("Intel thing", "Intel", "1.0", 0, @"PCI\VEN_8086&DEV_0001"),
        };
        var rows = DriverCheck.Compare(devices, pkg, false);
        Equal(DriverCheck.State.Ok, RowFor(rows, "Apple Audio Device").State, "newer than Boot Camp is fine");
        Check(RowFor(rows, "Apple Audio Device").Detail.Contains("newer than Boot Camp"), "newer is labelled");
        Equal("Audio", RowFor(rows, "Apple Audio Device").Part, "audio part");
        Equal(DriverCheck.State.Attention, RowFor(rows, "Broadcom Wi-Fi").State, "older than Boot Camp flagged");
        Equal("Wi-Fi", RowFor(rows, "Broadcom Wi-Fi").Part, "Wi-Fi part");
        Equal(DriverCheck.State.Attention, RowFor(rows, "USB Composite Device").State, "generic driver where Apple has one");
        Equal(DriverCheck.State.Info, RowFor(DriverCheck.Compare(devices, pkg, true), "USB Composite Device").State, "Touch Bar driven by openbootcamp is not a problem");
        Equal(2, RowFor(rows, "System Device").Count, "identical devices share a row");
        Equal(DriverCheck.State.Broken, RowFor(rows, "Camera").State, "no driver is red");
        Check(RowFor(rows, "Camera").Detail.Contains("AppleCamera64.inf"), "missing driver names Apple's INF");
        Check(RowFor(rows, "Mystery").Detail.Contains("Windows Update"), "missing and not in Apple's package");
        Equal(DriverCheck.State.Ok, RowFor(rows, "Apple USB Precision Trackpad").State, "Apple's driver from Windows Update is listed");
        Check(RowFor(rows, "Intel thing") == null, "unrelated working devices are left out");
        Equal(DriverCheck.State.Broken, rows[0].State, "problems first");
        Check(DriverCheck.ParseVersion("10.25.00.8") != null && DriverCheck.ParseVersion("n/a") == null, "version parsing");
        Equal(2, RowFor(rows, "System Device").DeviceIds.Count, "a shared row keeps every device for Use Apple's drivers");
        Equal("USB Composite Device", RowFor(rows, "USB Composite Device").DeviceIds[0], "amber row carries its device");
        Equal("Other", RowFor(rows, "Mystery").Part, "unknown broken device without a class");
        Equal("System", DriverCheck.UnmatchedPart("System"), "unknown System-class device: no chipset guess");
        Equal("Storage", DriverCheck.UnmatchedPart("hdc"), "unknown device: readable class");

        // Matched only through a compatible ID (a device class): Windows' driver is not flagged.
        var classPkg = new DriverCheck.Package { Id = "x" };
        classPkg.Drivers.Add(new DriverCheck.Driver { Inf = "AppleCamera64.inf", Folder = "AppleCamera", Class = "Image", Version = "6.1.6500.0", Ids = new[] { @"USB\CLASS_0E" } });
        var webcam = Dev("USB webcam", "Microsoft", "10.0.1", 0, @"USB\VID_1234&PID_0001", @"USB\CLASS_0E");
        webcam.Specific = 1;
        Equal(DriverCheck.State.Ok, DriverCheck.Compare(new System.Collections.Generic.List<DriverCheck.Device> { webcam }, classPkg, false)[0].State, "compatible-ID match is not amber");
        var gpuPkg = new DriverCheck.Package { Id = "y" };
        gpuPkg.Drivers.Add(new DriverCheck.Driver { Inf = "igdlh64.inf", Folder = "Graphics", Class = "Display", Version = "26.0.0.1", Ids = new[] { @"PCI\VEN_8086&DEV_3EA5" } });
        var gpu = Dev("Intel graphics", "Microsoft", "10.0.1", 0, @"PCI\VEN_8086&DEV_3EA5&SUBSYS_0000&REV_01", @"PCI\VEN_8086&DEV_3EA5");
        gpu.Specific = 1;
        Equal(DriverCheck.State.Attention, DriverCheck.Compare(new System.Collections.Generic.List<DriverCheck.Device> { gpu }, gpuPkg, false)[0].State, "PCI vendor+device compatible ID counts as specific");
        webcam.Specific = -1;
        Equal(DriverCheck.State.Attention, DriverCheck.Compare(new System.Collections.Generic.List<DriverCheck.Device> { webcam }, classPkg, false)[0].State, "hardware-ID match on a generic driver is amber");

        // The shipped driver list parses and knows this repo's reference Mac.
        string file = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\drivers\apple-drivers.json");
        var data = DriverCheck.Parse(System.IO.File.ReadAllText(file));
        DriverCheck.Package real = DriverCheck.ForModel("MacBookPro15,2", data);
        Check(real != null && real.Drivers.Count > 20, "MacBookPro15,2 has a driver list");
        Check(real != null && real.Drivers.Exists(d => d.Inf == "AppleAudio.inf" && d.Version == "6.1.7000.0"), "Apple audio driver version recorded");
        Check(DriverCheck.ForModel("MacBookPro99,9", data) == null, "unknown model has no list");
        // Every T2 Mac has a list (tools\Build-DriverManifests.ps1).
        foreach (string t2 in new[] { "MacBookPro15,1", "MacBookPro15,2", "MacBookPro15,3", "MacBookPro15,4", "MacBookPro16,1", "MacBookPro16,2", "MacBookPro16,3", "MacBookPro16,4",
            "MacBookAir8,1", "MacBookAir8,2", "MacBookAir9,1", "Macmini8,1", "iMac20,1", "iMac20,2", "iMacPro1,1", "MacPro7,1" })
        {
            DriverCheck.Package p = DriverCheck.ForModel(t2, data);
            Check(p != null && p.Drivers.Count > 20 && p.Drivers.Exists(d => DriverCheck.Part(d.Folder + " " + d.Inf, d.Class) == "Wi-Fi"), t2 + " has a driver list with Wi-Fi");
        }
        // And every other Mac in the app's model table (src\MacModels.cs).
        string models = System.IO.File.ReadAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\src\MacModels.cs"));
        int listed = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(models, "Add\\(\"([A-Za-z]+[0-9]+,[0-9]+)\""))
        {
            DriverCheck.Package p = DriverCheck.ForModel(m.Groups[1].Value, data);
            Check(p != null && p.Drivers.Count > 20, m.Groups[1].Value + " has a driver list");
            listed++;
        }
        Check(listed > 60, "model table read (" + listed + " models)");
        // Every driver in every list gets a readable part name, never a raw Windows class.
        var parts = new System.Collections.Generic.HashSet<string> { "Wi-Fi", "Bluetooth", "Trackpad", "Keyboard", "Touch Bar", "Camera", "Audio", "Graphics",
            "Ethernet", "Network", "Storage", "Card reader", "Intel chipset", "Apple system", "Modem" };
        var odd = new System.Collections.Generic.List<string>();
        foreach (object listedPkg in ((System.Collections.Generic.Dictionary<string, object>)data["packages"]).Values)
            foreach (object o in (System.Collections.ArrayList)((System.Collections.Generic.Dictionary<string, object>)listedPkg)["drivers"])
            {
                var d = (System.Collections.Generic.Dictionary<string, object>)o;
                string part = DriverCheck.Part(d["folder"] + " " + d["inf"], (string)d["class"]);
                if (!parts.Contains(part) && !odd.Contains(part)) odd.Add(part);
            }
        Check(odd.Count == 0, "every listed driver has a part name (odd: " + string.Join(", ", odd) + ")");
        Equal("Audio", DriverCheck.Part("10.22 IntcDAud.inf", "MEDIA"), "old Intel display audio is Audio");
        Equal("Wi-Fi", DriverCheck.Part("AtherosInstaller64.unpacked netathrx.inf", "Net"), "Atheros Wi-Fi");
        Equal("Storage", DriverCheck.Part("All cougide.inf", "hdc"), "IDE controller is Storage");
        // Reading the live device list works on any Windows PC.
        Check(DriverCheck.Installed().Count > 0, "installed devices read");
    }

    private static void Run(string name, Action test)
    {
        try { test(); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL  " + name + ": " + ex.GetType().Name + " " + ex.Message); }
    }

    [STAThread]
    private static int Main()
    {
        Run("EFI load option round trip", LoadOption);
        Run("Device path for a loader file", DevicePath);
        Run("bless XML", Xml);
        Run("Update check parsing", Updates);
        Run("Temperature units", Units_);
        Run("Report redaction", Redaction);
        Run("Touch Bar key hit testing", KeyAt);
        Run("Touch Bar frame size", Frame);
        Run("Mac model data", Models);
        Run("Helper output names", Helper);
        Run("Device path helpers", PathHelpers);
        Run("ThrottleStop add-on", ThrottleStop);
        Run("Wi-Fi adapter ids", WifiAdapterIds);
        Run("Driver check", Drivers);
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed;
    }

    // ---- EFI boot entries ----
    private static readonly Guid Part = new Guid("11223344-5566-7788-99aa-bbccddeeff00");

    private static byte[] Hd(int number)
    {
        var p = new List<byte> { 0x01, 0x01, 6, 0, 0, 0x1C, 0x04, 0x01, 42, 0 };
        p.AddRange(BitConverter.GetBytes((uint)number));
        p.AddRange(new byte[16]);
        p.AddRange(Guid.NewGuid().ToByteArray());
        p.Add(2); p.Add(2);
        p.AddRange(new byte[] { 0x7F, 0xFF, 4, 0 });
        return p.ToArray();
    }

    private static byte[] LoadOptionBytes(string description, byte[] path)
    {
        var o = new List<byte>();
        o.AddRange(BitConverter.GetBytes(1u));                    // LOAD_OPTION_ACTIVE
        o.AddRange(BitConverter.GetBytes((ushort)path.Length));
        o.AddRange(Encoding.Unicode.GetBytes(description + "\0"));
        o.AddRange(path);
        return o.ToArray();
    }

    private static void LoadOption()
    {
        byte[] path = MacBoot.DevicePath(Hd(1), 3, 2048, 1000000, Part, @"\EFI\fedora\shimx64.efi");
        StartupEntry e = StartupEntry.Parse(7, LoadOptionBytes("Fedora", path));
        Equal("Fedora", e.Description, "description");
        Equal(Part, e.Partition, "partition GUID");
        Equal(@"\EFI\fedora\shimx64.efi", e.FilePath, "loader path");
        Check(!e.MacLoader, "Fedora is not a macOS loader");

        byte[] mac = MacBoot.DevicePath(Hd(1), 2, 2048, 1000000, Part, @"\System\Library\CoreServices\boot.efi");
        Check(StartupEntry.Parse(8, LoadOptionBytes("Mac OS X", mac)).MacLoader, "boot.efi is a macOS loader");

        bool threw = false;
        try { StartupEntry.Parse(9, new byte[] { 1, 0, 0, 0 }); } catch (Exception) { threw = true; }
        Check(threw, "truncated load option is rejected");
    }

    private static void DevicePath()
    {
        byte[] existing = Hd(4);
        byte[] plain = MacBoot.DevicePath(existing, 2, 409640, 1000, Part);
        Equal(6 + 42 + 4, plain.Length, "controller + HD + end");
        Equal((byte)0x01, plain[0], "controller part kept");
        Equal(2u, BitConverter.ToUInt32(plain, 6 + 4), "partition number");
        Equal(409640ul, BitConverter.ToUInt64(plain, 6 + 8), "start LBA");
        byte[] guid = new byte[16]; Array.Copy(plain, 6 + 24, guid, 0, 16);
        Equal(Part, new Guid(guid), "partition GUID");
        Equal((byte)0x7F, plain[plain.Length - 4], "end node");

        byte[] withFile = MacBoot.DevicePath(existing, 2, 409640, 1000, Part, @"\EFI\a.efi");
        int file = 6 + 42;
        Equal((byte)0x04, withFile[file], "file node type");
        Equal((byte)0x04, withFile[file + 1], "file node subtype");
        Equal(4 + (@"\EFI\a.efi".Length + 1) * 2, (int)BitConverter.ToUInt16(withFile, file + 2), "file node length");

        bool threw = false;
        try { MacBoot.DevicePath(new byte[] { 0x7F, 0xFF, 4, 0 }, 1, 0, 0, Part); } catch (InvalidOperationException) { threw = true; }
        Check(threw, "a stored path without a disk is rejected");
    }

    private static void Xml()
    {
        string x = Encoding.ASCII.GetString(MacBoot.Xml(Part, 0, 2)).TrimEnd('\0');
        Check(x.Contains(Part.ToString().ToUpperInvariant()), "UUID upper case");
        Check(x.Contains("disk0s2"), "BSD name");
        Check(!x.Contains("MediaFilePath"), "no file entry for macOS");
        string f = Encoding.ASCII.GetString(MacBoot.Xml(Part, 0, 1, @"\EFI\a&b.efi")).TrimEnd('\0');
        Check(f.Contains("MediaFilePath") && f.Contains(@"\EFI\a&amp;b.efi"), "file entry escaped");
    }

    // ---- update check ----
    private static void Updates()
    {
        string sha = new string('a', 64);
        string json = "[{\"tag_name\":\"v0.4.1\",\"assets\":[{\"name\":\"openbootcamp-setup-0.4.1.exe\",\"digest\":\"sha256:" + new string('b', 64) + "\"}]},"
            + "{\"tag_name\":\"v0.10.0\",\"assets\":[{\"name\":\"openbootcamp-setup-0.10.0.exe\",\"digest\":\"sha256:" + sha + "\"}]},"
            + "{\"tag_name\":\"v0.9.9\",\"assets\":[]}]";
        var r = new UpdateCheck.Result();
        UpdateCheck.Parse(json, r);
        Equal(new Version(0, 10, 0), r.Latest, "newest by version, not by text");
        Equal(sha, r.SetupSha256, "digest of the newest installer");
        Check(r.SetupUrl != null && r.SetupUrl.EndsWith("/v0.10.0/openbootcamp-setup-0.10.0.exe"), "installer URL");

        var none = new UpdateCheck.Result();
        UpdateCheck.Parse("[{\"tag_name\":\"v1.0.0\",\"assets\":[{\"name\":\"other.zip\"}]}]", none);
        Check(none.SetupUrl == null && none.Page != null, "release without installer offers the page");

        var empty = new UpdateCheck.Result();
        UpdateCheck.Parse("[]", empty);
        Check(empty.Error != null, "no releases is an error");
    }

    // ---- temperature units ----
    private static void SetUnits(int mode)
    {
        typeof(Units).GetField("mode", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, (int?)mode);
    }

    private static void Units_()
    {
        Equal(212.0, Units.ToF(100), "100 °C");
        Equal(32.0, Units.ToF(0), "0 °C");
        SetUnits(Units.Celsius);
        Check(Units.Format(45).EndsWith("°C") && Units.Format(45).StartsWith("45"), "Celsius");
        SetUnits(Units.Fahrenheit);
        Check(Units.Format(45).StartsWith("113") && Units.Format(45).EndsWith("°F"), "Fahrenheit");
        Equal("113", Units.Axis(45), "axis in °F");
        SetUnits(Units.Both);
        Check(Units.Format(45).Contains("°C / ") && Units.Format(45).EndsWith("°F"), "both");
        Equal("45/113", Units.Axis(45), "axis in both");
        SetUnits(Units.Celsius);
    }

    // ---- report redaction ----
    private static void Redaction()
    {
        string r = Probes.Redact("trackpad | USB\\VID_05AC&PID_0277\\FM7804403KAGJCQAP+RDN | x\n"
            + "bar | USB\\VID_05AC&PID_8302\\0000000000000000 | y\n"
            + "kbd | USB\\VID_05AC&PID_0277&MI_01\\7&108C8EA7&0&0001 | z\n"
            + "wifi 3C:22:FB:01:02:03\n"
            + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\AppData\n");
        Check(!r.Contains("FM7804403KAGJCQAP"), "USB serial removed");
        Check(r.Contains("PID_8302\\0000000000000000"), "all-zero ID kept");
        Check(r.Contains("7&108C8EA7&0&0001"), "instance path kept");
        Check(!r.Contains("3C:22:FB") && r.Contains("[mac]"), "MAC removed");
        Check(!r.Contains(Environment.UserName + "\\AppData") && r.Contains("%USERPROFILE%"), "profile path removed");
        Check(Probes.CommonName("MacBook-Pro") && Probes.CommonName("USER"), "ordinary words are not treated as names");
        Check(!Probes.CommonName("alex-laptop"), "real names are still removed");
    }

    // ---- Touch Bar ----
    private static void KeyAt()
    {
        var keys = new List<TouchBarKey> { new TouchBarKey(0) { Width = 1 }, new TouchBarKey(0) { Width = 2 }, new TouchBarKey(0) { Width = 1 } };
        Equal(0, TouchBarLayout.KeyAt(keys, 0), "left edge");
        Equal(2, TouchBarLayout.KeyAt(keys, 1), "right edge");
        Equal(-1, TouchBarLayout.KeyAt(keys, 1.5), "outside");
        Equal(-1, TouchBarLayout.KeyAt(keys, Double.NaN), "NaN");
        Equal(-1, TouchBarLayout.KeyAt(new List<TouchBarKey>(), 0.5), "no keys");
        int last = 0;
        bool ordered = true;
        for (double p = 0; p <= 1; p += 0.01)
        {
            int k = TouchBarLayout.KeyAt(keys, p);
            if (k < last) ordered = false;
            last = k;
        }
        Check(ordered && last == 2, "keys left to right");
        Equal(1, TouchBarLayout.KeyAt(keys, 0.5), "wide middle key");
    }

    private static void Frame()
    {
        Check(TouchBarDisplay.Width == 2170 || TouchBarDisplay.Width == 2008, "panel width is a known size");
        Equal(TouchBarDisplay.Width == 2008, MacModels.PhysicalEscape, "width follows the esc key");
        Equal(16 + TouchBarDisplay.Width * 60 * 3, TouchBarDisplay.FrameBytes, "frame bytes");
        using (var image = new Bitmap(TouchBarDisplay.Width, 60))
        {
            using (Graphics g = Graphics.FromImage(image)) g.Clear(Color.FromArgb(10, 20, 30));
            byte[] frame = TouchBarDisplay.Encode(image);
            Equal(TouchBarDisplay.FrameBytes, frame.Length, "encoded length");
        }
        bool threw = false;
        using (var wrong = new Bitmap(100, 60))
            try { TouchBarDisplay.Encode(wrong); } catch (ArgumentException) { threw = true; }
        Check(threw, "wrong-size image rejected");
    }

    private static void Helper()
    {
        string t = HelperOutput.NewToken();
        Check(HelperOutput.PathFor(t).EndsWith(t + ".txt"), "token becomes a file name");
        foreach (string bad in new[] { "..\\..\\Windows\\x", "C:\\Windows\\win.ini", "", "ABC", new string('a', 31) })
        {
            bool threw = false;
            try { HelperOutput.PathFor(bad); } catch (ArgumentException) { threw = true; }
            Check(threw, "rejects " + bad);
        }
    }

    private static void PathHelpers()
    {
        byte[] path = MacBoot.DevicePath(Hd(1), 3, 2048, 1000, Part, @"\EFI\fedora\shimx64.efi");
        Equal(Part, MacBoot.PathPartition(path), "partition of a full path");
        Equal(Guid.Empty, MacBoot.PathPartition(new byte[] { 0x7F, 0xFF, 4, 0 }), "no partition");
        Equal(Guid.Empty, MacBoot.PathPartition(new byte[] { 1, 1, 200, 0 }), "bad length is safe");
        byte[] option = LoadOptionBytes("Fedora", path);
        byte[] back = MacBoot.LoadOptionPath(option);
        Check(back != null && back.Length == path.Length && MacBoot.PathPartition(back) == Part, "load option path round trip");
        Check(MacBoot.LoadOptionPath(new byte[] { 1, 0, 0, 0, 50, 0, 65, 0, 0, 0 }) == null, "truncated load option");
    }

    // ---- model data ----
    private static void Models()
    {
        var all = (Dictionary<string, MacModel>)typeof(MacModels).GetField("All", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Check(all.Count > 30, "model table loaded");
        foreach (MacModel m in all.Values)
        {
            Check(!String.IsNullOrEmpty(m.Name), m.Id + " has a name");
            Check(m.Cpu != null && m.Cpu.Tdp > 0, m.Id + " has a CPU class");
            if (m.Burst > 0 && m.Sustained > 0) Check(m.Burst >= m.Sustained, m.Id + " burst >= sustained");
            if (m.Sustained > 0) Check(m.Sustained <= m.Cpu.Tdp * 2.5, m.Id + " sustained within reason");
            if (m.Sustained > 0 || m.Burst > 0) Check(!String.IsNullOrEmpty(m.Source), m.Id + " measurement has a source");
            if (m.TouchBar) Check(m.T2 || m.Id.StartsWith("MacBookPro13,") || m.Id.StartsWith("MacBookPro14,"), m.Id + " Touch Bar Macs are 2016+");
        }
        Check(all.ContainsKey("MacBookPro16,1") && all.ContainsKey("MacBookPro15,2"), "tester's and dev's Macs are known");
    }
}
