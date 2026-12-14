using System;
using System.Collections.Generic;
using Microsoft.Win32;

// What openbootcamp knows about each Intel Mac model. Anything not listed still works where the
// hardware itself reports support (fans and charge limit are probed through the SMC at run time).
internal sealed class MacModel
{
    internal string Id, Name;
    internal bool T2, TouchBar, Laptop;
    internal int Fans;                  // expected fan count (0 = fanless); the SMC's FNum always wins
    internal CpuClass Cpu;              // Intel's rated TDP class of the CPUs this model shipped with
    internal bool PrecisionTrackpad;    // Apple's Boot Camp driver already provides a precision touchpad
    // What the machine actually does under a long all-core load (package watts), from published
    // measurements (see Source). 0 = no reliable measurement found.
    internal int Sustained, Burst;
    internal string Source;
}

// Intel's rated TDP (PL1) for the CPU family a model shipped with. Used until the service has read
// the installed CPU's own rating (MSR_PKG_POWER_INFO), which then replaces it.
internal sealed class CpuClass
{
    internal string Name;
    internal int Tdp;

    internal static readonly CpuClass Y5 = new CpuClass { Name = "Y-series", Tdp = 5 };     // 2015–17 MacBook (4.5 W)
    internal static readonly CpuClass Y7 = new CpuClass { Name = "Y-series", Tdp = 7 };     // i5-8210Y
    internal static readonly CpuClass Y10 = new CpuClass { Name = "Y-series", Tdp = 10 };   // Ice Lake NG4/NG7
    internal static readonly CpuClass U15 = new CpuClass { Name = "U-series", Tdp = 15 };
    internal static readonly CpuClass U17 = new CpuClass { Name = "U-series", Tdp = 17 };   // Ivy Bridge ULV
    internal static readonly CpuClass M35 = new CpuClass { Name = "mobile", Tdp = 35 };     // dual-core mobile (2012–13)
    internal static readonly CpuClass U28 = new CpuClass { Name = "U-series", Tdp = 28 };
    internal static readonly CpuClass H45 = new CpuClass { Name = "H-series", Tdp = 45 };
    internal static readonly CpuClass H47 = new CpuClass { Name = "H-series", Tdp = 47 };   // Haswell/Broadwell HQ
    internal static readonly CpuClass S65 = new CpuClass { Name = "desktop", Tdp = 65 };
    internal static readonly CpuClass S77 = new CpuClass { Name = "desktop", Tdp = 77 };
    internal static readonly CpuClass S84 = new CpuClass { Name = "desktop", Tdp = 84 };
    internal static readonly CpuClass S125 = new CpuClass { Name = "desktop", Tdp = 125 };
    internal static readonly CpuClass E130 = new CpuClass { Name = "Xeon E5", Tdp = 130 };
    internal static readonly CpuClass W140 = new CpuClass { Name = "Xeon W", Tdp = 140 };
    internal static readonly CpuClass W205 = new CpuClass { Name = "Xeon W", Tdp = 205 };
}

// Quiet / Balanced / Turbo (PL1 sustained, PL2 burst) and slider limits, all in watts.
internal sealed class PowerProfile
{
    internal string Name;
    internal int Tdp;
    internal int[][] Presets;
    internal int MinPl1, MaxPl1, MaxPl2;
    internal string RangeSource;       // where the slider range comes from
}

internal static class MacModels
{
    private static readonly Dictionary<string, MacModel> All = new Dictionary<string, MacModel>(StringComparer.OrdinalIgnoreCase);
    private static MacModel current;

    private static MacModel Add(string id, string name, int fans, bool t2, bool touchBar, bool laptop, CpuClass cpu, bool precision)
    {
        return All[id] = new MacModel { Id = id, Name = name, Fans = fans, T2 = t2, TouchBar = touchBar, Laptop = laptop, Cpu = cpu, PrecisionTrackpad = precision };
    }

    private static void Measured(this MacModel m, int sustained, int burst, string source)
    {
        m.Sustained = sustained; m.Burst = burst; m.Source = source;
    }

    private const string Nbc = "https://www.notebookcheck.net/";

    static MacModels()
    {
        // T2 Macs (2018–2020): Apple's Boot Camp drivers include a precision touchpad.
        // MBP 15 2018 i9-8950HK: ~90 W at the start, 47–52 W sustained. (i7-8850H: 37.5 W in the Cinebench loop.)
        Add("MacBookPro15,1", "MacBook Pro (15-inch, 2018–2019)", 2, true, true, true, CpuClass.H45, true)
            .Measured(47, 90, Nbc + "Apple-MacBook-Pro-15-2018-2-9-GHz-i9-Vega-20-Laptop-Review.423029.0.html");
        Add("MacBookPro15,3", "MacBook Pro (15-inch, Vega graphics, 2018–2019)", 2, true, true, true, CpuClass.H45, true)
            .Measured(47, 90, Nbc + "Apple-MacBook-Pro-15-2018-2-9-GHz-i9-Vega-20-Laptop-Review.423029.0.html");
        // MBP 13 2018 i5-8259U: 48–49 W for ~5 s, then 20–40 W in macOS; 31 W steady in Notebookcheck's Windows test.
        Add("MacBookPro15,2", "MacBook Pro (13-inch, 2018–2019, four Thunderbolt 3 ports)", 2, true, true, true, CpuClass.U28, true)
            .Measured(31, 49, Nbc + "Apple-MacBook-Pro-13-2018-Touch-Bar-i5-Laptop-Review.316648.0.html");
        // MBP 13 2019 two ports i5-8257U: ~40 W burst, 27–29 W sustained. The 2020 two-port model has the same CPU and chassis.
        Add("MacBookPro15,4", "MacBook Pro (13-inch, 2019, two Thunderbolt 3 ports)", 1, true, true, true, CpuClass.U15, true)
            .Measured(28, 40, Nbc + "Apple-MacBook-Pro-13-2019-Entry-Level-Pro-with-Touch-Bar-in-review.452940.0.html");
        Add("MacBookPro16,3", "MacBook Pro (13-inch, 2020, two Thunderbolt 3 ports)", 1, true, true, true, CpuClass.U15, true)
            .Measured(28, 40, Nbc + "Apple-MacBook-Pro-13-2019-Entry-Level-Pro-with-Touch-Bar-in-review.452940.0.html");
        // MBP 13 2020 i5-1038NG7: "3.3 GHz at 35 W" sustained (33 W was the 2019 model). No burst figure.
        Add("MacBookPro16,2", "MacBook Pro (13-inch, 2020, four Thunderbolt 3 ports)", 2, true, true, true, CpuClass.U28, true)
            .Measured(35, 0, Nbc + "MacBook-Pro-13-2020-in-Review-Apple-s-subnotebook-only-gets-the-mandatory-update.467617.0.html");
        // MBP 16 2019: Notebookcheck gives only whole-system power, no CPU package figure.
        Add("MacBookPro16,1", "MacBook Pro (16-inch, 2019)", 2, true, true, true, CpuClass.H45, true);
        Add("MacBookPro16,4", "MacBook Pro (16-inch, Radeon Pro 5600M, 2019)", 2, true, true, true, CpuClass.H45, true);
        // Air 2018 i5-8210Y: almost 15 W for ~10 s, then 10.3–10.4 W. The 2019 Air has the same CPU.
        Add("MacBookAir8,1", "MacBook Air (Retina, 13-inch, 2018)", 1, true, false, true, CpuClass.Y7, true)
            .Measured(10, 15, Nbc + "Apple-MacBook-Air-2018-i5-256-GB-Laptop-Review.357481.0.html");
        Add("MacBookAir8,2", "MacBook Air (Retina, 13-inch, 2019)", 1, true, false, true, CpuClass.Y7, true)
            .Measured(10, 15, Nbc + "Apple-MacBook-Air-2018-i5-256-GB-Laptop-Review.357481.0.html");
        // Air 2020 i3-1000NG4: up to 18 W, 10–11 W sustained (i5: 11.6 W).
        Add("MacBookAir9,1", "MacBook Air (Retina, 13-inch, 2020)", 1, true, false, true, CpuClass.Y10, true)
            .Measured(11, 18, Nbc + "Apple-MacBook-Air-2020-Review-Is-the-Core-i3-the-better-choice.465534.0.html");
        Add("Macmini8,1", "Mac mini (2018)", 1, true, false, false, CpuClass.S65, false);
        Add("iMac20,1", "iMac (Retina 5K, 27-inch, 2020)", 1, true, false, false, CpuClass.S65, false);
        // iMac 2020 i9-10910: 160 W at the start, 115–120 W sustained in Cinebench.
        Add("iMac20,2", "iMac (Retina 5K, 27-inch, 2020, Core i9)", 1, true, false, false, CpuClass.S125, false)
            .Measured(117, 160, Nbc + "Apple-iMac-27-Mid-2020-Review-The-All-in-One-gets-a-matte-display.503306.0.html");
        Add("iMacPro1,1", "iMac Pro (2017)", 2, true, false, false, CpuClass.W140, false);
        Add("MacPro7,1", "Mac Pro (2019)", 4, true, false, false, CpuClass.W205, false);

        // 2016–2017 MacBook Pros (T1 Touch Bar on 13,2 13,3 14,2 14,3).
        // MBP 13 2016 i5-6267U: 35 W steady in Prime95 + FurMark.
        Add("MacBookPro13,2", "MacBook Pro (13-inch, 2016, four Thunderbolt 3 ports)", 2, false, true, true, CpuClass.U28, false)
            .Measured(35, 0, Nbc + "Apple-MacBook-Pro-13-Late-2016-2-9-GHz-i5-Touch-Bar-Notebook-Review.185639.0.html");
        Add("MacBookPro13,3", "MacBook Pro (15-inch, 2016)", 2, false, true, true, CpuClass.H45, false);
        // MBP 13 2017 i5-7267U drops to ~10 W in Notebookcheck's stress test (thermal throttling), so it isn't used as a target.
        Add("MacBookPro14,2", "MacBook Pro (13-inch, 2017, four Thunderbolt 3 ports)", 2, false, true, true, CpuClass.U28, false);
        Add("MacBookPro14,3", "MacBook Pro (15-inch, 2017)", 2, false, true, true, CpuClass.H45, false);
        Add("MacBookPro13,1", "MacBook Pro (13-inch, 2016, two Thunderbolt 3 ports)", 1, false, false, true, CpuClass.U15, false);
        // MBP 13 2017 two ports i5-7360U: 23–24 W in the stress test.
        Add("MacBookPro14,1", "MacBook Pro (13-inch, 2017, two Thunderbolt 3 ports)", 1, false, false, true, CpuClass.U15, false)
            .Measured(23, 0, Nbc + "Apple-MacBook-Pro-13-Mid-2017-i5-without-Touch-Bar-Review.234282.0.html");

        // 2015–2017 models with published measurements.
        // MBP 15 2015 i7-4870HQ: 63 W at the start, 47 W at the end of the loop.
        Add("MacBookPro11,4", "MacBook Pro (Retina, 15-inch, Mid 2015)", 2, false, false, true, CpuClass.H47, false)
            .Measured(47, 63, Nbc + "Apple-MacBook-Pro-Retina-15-Mid-2015-Review.144402.0.html");
        Add("MacBookPro11,5", "MacBook Pro (Retina, 15-inch, Mid 2015, Radeon)", 2, false, false, true, CpuClass.H47, false)
            .Measured(47, 63, Nbc + "Apple-MacBook-Pro-Retina-15-Mid-2015-Review.144402.0.html");
        // MBP 13 2015 i5-5257U: "clearly below 20 W" in Cinebench (no exact figure).
        Add("MacBookPro12,1", "MacBook Pro (Retina, 13-inch, Early 2015)", 1, false, false, true, CpuClass.U28, false);
        // Air 2015 i7-5650U: ~22 W max; stays 5–7 W over its 15 W TDP (21 W is the middle of that, not a direct reading).
        Add("MacBookAir7,2", "MacBook Air (13-inch, 2015–2017)", 1, false, false, true, CpuClass.U15, false)
            .Measured(21, 22, Nbc + "Apple-MacBook-Air-13-2015-Notebook-Review.144375.0.html");
        Add("MacBookAir7,1", "MacBook Air (11-inch, 2015)", 1, false, false, true, CpuClass.U15, false);
        // 2012–2014 Intel Macs (rated TDP class; the CPU's own rating from MSR 0x614 refines it).
        Add("MacBookAir5,1", "MacBook Air (11-inch, Mid 2012)", 1, false, false, true, CpuClass.U17, false);
        Add("MacBookAir5,2", "MacBook Air (13-inch, Mid 2012)", 1, false, false, true, CpuClass.U17, false);
        Add("MacBookAir6,1", "MacBook Air (11-inch, Mid 2013 / Early 2014)", 1, false, false, true, CpuClass.U15, false);
        Add("MacBookAir6,2", "MacBook Air (13-inch, Mid 2013 / Early 2014)", 1, false, false, true, CpuClass.U15, false);
        Add("MacBookPro9,1", "MacBook Pro (15-inch, Mid 2012)", 2, false, false, true, CpuClass.H45, false);
        Add("MacBookPro9,2", "MacBook Pro (13-inch, Mid 2012)", 1, false, false, true, CpuClass.M35, false);
        Add("MacBookPro10,1", "MacBook Pro (Retina, 15-inch, Mid 2012 / Early 2013)", 2, false, false, true, CpuClass.H45, false);
        Add("MacBookPro10,2", "MacBook Pro (Retina, 13-inch, Late 2012 / Early 2013)", 2, false, false, true, CpuClass.M35, false);
        Add("MacBookPro11,1", "MacBook Pro (Retina, 13-inch, Late 2013 / Mid 2014)", 2, false, false, true, CpuClass.U28, false);
        Add("MacBookPro11,2", "MacBook Pro (Retina, 15-inch, Late 2013 / Mid 2014)", 2, false, false, true, CpuClass.H47, false);
        Add("MacBookPro11,3", "MacBook Pro (Retina, 15-inch, Late 2013 / Mid 2014, GeForce)", 2, false, false, true, CpuClass.H47, false);
        Add("iMac13,1", "iMac (21.5-inch, Late 2012)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac13,2", "iMac (27-inch, Late 2012)", 1, false, false, false, CpuClass.S77, false);
        Add("iMac14,1", "iMac (21.5-inch, Late 2013)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac14,2", "iMac (27-inch, Late 2013)", 1, false, false, false, CpuClass.S84, false);
        Add("iMac14,3", "iMac (21.5-inch, Late 2013, GeForce)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac14,4", "iMac (21.5-inch, Mid 2014)", 1, false, false, false, CpuClass.U15, false);
        Add("iMac15,1", "iMac (Retina 5K, 27-inch, Late 2014 / Mid 2015)", 1, false, false, false, CpuClass.S84, false);
        Add("iMac16,1", "iMac (21.5-inch, Late 2015)", 1, false, false, false, CpuClass.U15, false);
        Add("iMac16,2", "iMac (Retina 4K, 21.5-inch, Late 2015)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac17,1", "iMac (Retina 5K, 27-inch, Late 2015)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac18,1", "iMac (21.5-inch, 2017)", 1, false, false, false, CpuClass.U15, false);
        Add("iMac18,2", "iMac (Retina 4K, 21.5-inch, 2017)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac18,3", "iMac (Retina 5K, 27-inch, 2017)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac19,1", "iMac (Retina 5K, 27-inch, 2019)", 1, false, false, false, CpuClass.S65, false);
        Add("iMac19,2", "iMac (Retina 4K, 21.5-inch, 2019)", 1, false, false, false, CpuClass.S65, false);
        Add("Macmini6,1", "Mac mini (Late 2012)", 1, false, false, false, CpuClass.M35, false);
        Add("Macmini6,2", "Mac mini (Late 2012, quad-core)", 1, false, false, false, CpuClass.H45, false);
        Add("Macmini7,1", "Mac mini (Late 2014)", 1, false, false, false, CpuClass.U28, false);
        Add("MacPro6,1", "Mac Pro (Late 2013)", 1, false, false, false, CpuClass.E130, false);
        Add("MacBook8,1", "MacBook (Retina, 12-inch, 2015)", 0, false, false, true, CpuClass.Y5, false);
        Add("MacBook9,1", "MacBook (Retina, 12-inch, 2016)", 0, false, false, true, CpuClass.Y5, false);
        Add("MacBook10,1", "MacBook (Retina, 12-inch, 2017)", 0, false, false, true, CpuClass.Y5, false);
        // 2011 Intel Macs: preliminary (rated TDP class only; Boot Camp officially stops at Windows 8.1
        // on most of them, but Windows 10/11 runs). Fan counts are expectations: the SMC's FNum wins.
        Add("MacBookPro8,1", "MacBook Pro (13-inch, Early/Late 2011)", 1, false, false, true, CpuClass.M35, false);
        Add("MacBookPro8,2", "MacBook Pro (15-inch, Early/Late 2011)", 2, false, false, true, CpuClass.H45, false);
        Add("MacBookPro8,3", "MacBook Pro (17-inch, Early/Late 2011)", 2, false, false, true, CpuClass.H45, false);
        Add("MacBookAir4,1", "MacBook Air (11-inch, Mid 2011)", 1, false, false, true, CpuClass.U17, false);
        Add("MacBookAir4,2", "MacBook Air (13-inch, Mid 2011)", 1, false, false, true, CpuClass.U17, false);
        Add("iMac12,1", "iMac (21.5-inch, Mid 2011)", 3, false, false, false, CpuClass.S65, false);
        Add("iMac12,2", "iMac (27-inch, Mid 2011)", 3, false, false, false, CpuClass.S65, false);
        Add("Macmini5,1", "Mac mini (Mid 2011)", 1, false, false, false, CpuClass.M35, false);
        Add("Macmini5,2", "Mac mini (Mid 2011, faster CPU)", 1, false, false, false, CpuClass.M35, false);
        Add("Macmini5,3", "Mac mini Server (Mid 2011)", 1, false, false, false, CpuClass.H45, false);
        Add("MacPro5,1", "Mac Pro (Mid 2010 / Mid 2012)", 4, false, false, false, CpuClass.E130, false);
    }

    // For a model missing from the table (a newer identifier, a typo in this list, a Hackintosh-style
    // board): read what the hardware itself shows, so its features are offered instead of hidden.
    // T2 Macs have Apple's iBridge USB device (05AC:8233); Touch Bar Macs on T2 expose the Touch
    // Bar/keyboard composite (05AC:8302); a battery means a laptop.
    private static bool DeviceKnown(string usbId)
    {
        try { using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\" + usbId)) return k != null; }
        catch (Exception) { return false; }
    }

    private static MacModel Detect(string id)
    {
        bool t2 = DeviceKnown("VID_05AC&PID_8233");
        bool touchBar = t2 && DeviceKnown("VID_05AC&PID_8302");
        bool laptop = id.StartsWith("MacBook", StringComparison.OrdinalIgnoreCase);
        try { laptop |= System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery; }
        catch (Exception) { }
        return new MacModel
        {
            Id = id, Name = id + (t2 ? " (T2, preliminary support)" : " (preliminary support)"),
            Fans = -1, T2 = t2, TouchBar = touchBar, Laptop = laptop, Cpu = null,
            PrecisionTrackpad = t2 && laptop   // Apple's T2 Boot Camp trackpad driver is a precision touchpad
        };
    }

    // Whether this model is in the table (fully described) or was detected from the hardware.
    internal static bool Known { get { return All.ContainsKey(Current.Id ?? ""); } }

    // This Mac's identifier (e.g. MacBookPro15,2), from the firmware tables.
    internal static string Identifier()
    {
        using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            return bios == null ? "" : (bios.GetValue("SystemProductName") as string ?? "");
    }

    internal static bool IsMac()
    {
        using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            return bios != null && String.Equals(bios.GetValue("SystemManufacturer") as string, "Apple Inc.", StringComparison.OrdinalIgnoreCase);
    }

    // Known models from the table; any other Mac gets a description built from its identifier.
    // Models with a physical esc key beside the Touch Bar.
    internal static bool PhysicalEscape
    {
        get { MacModel m = Current; return m != null && m.Id != null && m.Id.StartsWith("MacBookPro16,", StringComparison.OrdinalIgnoreCase); }
    }

    internal static MacModel Current
    {
        get
        {
            if (current != null) return current;
            string id = Identifier();
            MacModel known;
            if (All.TryGetValue(id, out known)) return current = known;
            return current = Detect(id);
        }
    }

    // The installed CPU's rated power (MSR_PKG_POWER_INFO), read by the service. 0 until known.
    // Apple's firmware programs PL1 = 100 W, so the startup limit can't be used as the rating.
    internal static double FirmwareTdp;

    // Presets, from Intel's rating and what the machine measurably sustains:
    //   Quiet    PL1 60 % of TDP, PL2 = TDP          (cool and quiet, below the rating)
    //   Balanced PL1 = what Apple's own tuning sustains (measured), or TDP; PL2 = measured burst, or 1.4 × TDP
    //   Turbo    PL1 = 1.3 × the higher of those (1.15 × measured sustained); PL2 = measured burst, or 1.6 × TDP
    //   Sliders  measured burst is the ceiling (the most Apple's own firmware lets this Mac draw);
    //            without measurements up to 1.6 × / 1.8 × TDP for notebooks.
    internal static PowerProfile Power
    {
        get
        {
            MacModel m = Current;
            // Unknown CPU: a typical notebook or desktop part, by the kind of Mac.
            double t = FirmwareTdp >= 3 && FirmwareTdp <= 300 ? FirmwareTdp : m.Cpu != null ? m.Cpu.Tdp : m.Laptop ? 28 : 65;
            double floor = t < 8 ? 3 : 5;   // 4.5 W MacBook CPUs must be able to go below their rating
            Func<double, int> w = x => (int)Math.Max(floor, Math.Round(x));
            double sustained = m.Sustained > 0 ? m.Sustained : t;
            double burst = m.Burst > 0 ? m.Burst : t * 1.4;
            double top = Math.Max(t, sustained);
            var p = new PowerProfile
            {
                Tdp = w(t),
                Name = t.ToString("0") + " W " + (m.Cpu != null ? m.Cpu.Name : "CPU") + (m.Sustained > 0 ? ", sustains ~" + m.Sustained + " W" : ""),
                Presets = new[]
                {
                    new[] { w(t * 0.6), w(t) },
                    new[] { w(sustained), w(Math.Max(sustained, burst)) },
                    new[] { w(top * 1.3), w(m.Burst > 0 ? m.Burst : t * 1.6) }
                },
                MaxPl1 = w(top * 1.6),
                MaxPl2 = w(t * 1.8)
            };
            // Custom sliders: from what Apple's own tuning measurably does on this model (its burst is
            // the highest power Apple lets the CPU draw), else from Intel's rating (cTDP-down to PL2).
            if (m.Burst > 0)
            {
                // Sustained power is what the chassis can cool: allow a bit above it, not the burst level.
                p.MinPl1 = w(Math.Min(t, sustained) * 0.5);
                p.MaxPl1 = w(Math.Min(m.Burst, Math.Max(sustained * 1.25, t)));
                p.MaxPl2 = w(m.Burst);   // never past what Apple's own tuning draws on this model
                p.Presets[2][0] = w(Math.Min(sustained * 1.15, p.MaxPl1));
                p.RangeSource = "Apple's measured limits on this model (" + m.Sustained + " W sustained, " + m.Burst + " W burst)";
            }
            else
            {
                p.MinPl1 = w(t * 0.5);
                // Desktops: no big short-term headroom above a 65–205 W rating (Intel's PL2 is ~1.25x).
                // Notebooks: up to 60 % over the rating, but at most 20 W over it (a 45 W 16-inch tops out near 65 W).
                p.MaxPl1 = w(m.Laptop ? Math.Min(t * 1.6, t + 20) : t * 1.25);
                p.MaxPl2 = w(t * (m.Laptop ? 1.8 : 1.6));
                p.RangeSource = "Intel's rating for this CPU (" + w(t) + " W)";
            }
            for (int i = 0; i < 3; i++)
            {
                p.Presets[i][0] = Math.Max(p.MinPl1, Math.Min(p.MaxPl1, p.Presets[i][0]));
                p.Presets[i][1] = Math.Max(p.Presets[i][0], Math.Min(p.MaxPl2, p.Presets[i][1]));
            }
            p.Presets[2][1] = Math.Max(p.Presets[2][1], p.Presets[2][0]);
            p.MaxPl2 = Math.Max(p.MaxPl2, p.MaxPl1);
            return p;
        }
    }
}
