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
    internal CpuClass Cpu;              // null: power limits unknown (desktop Xeons, pre-2018 models)
    internal bool PrecisionTrackpad;    // Apple's Boot Camp driver already provides a precision touchpad
}

// Power limits (watts) for a CPU family, as Quiet, Balanced, Turbo (PL1 sustained, PL2 burst) and
// the highest sustained/burst values the sliders allow. Balanced is Intel's rated TDP; Turbo stays
// within what the chassis is cooled for. All of these are clamped to what the CPU itself accepts.
internal sealed class CpuClass
{
    internal string Name;
    internal int[][] Presets;           // { {pl1, pl2} Quiet, Balanced, Turbo }
    internal int MaxPl1, MaxPl2;

    internal static readonly CpuClass Y7 = new CpuClass { Name = "7 W (Y-series)", Presets = new[] { new[] { 5, 7 }, new[] { 7, 12 }, new[] { 10, 15 } }, MaxPl1 = 12, MaxPl2 = 18 };
    internal static readonly CpuClass Y10 = new CpuClass { Name = "10 W (Y-series)", Presets = new[] { new[] { 6, 9 }, new[] { 10, 15 }, new[] { 13, 20 } }, MaxPl1 = 15, MaxPl2 = 25 };
    internal static readonly CpuClass U15 = new CpuClass { Name = "15 W (U-series)", Presets = new[] { new[] { 9, 15 }, new[] { 15, 25 }, new[] { 25, 35 } }, MaxPl1 = 30, MaxPl2 = 44 };
    internal static readonly CpuClass U28 = new CpuClass { Name = "28 W (U-series)", Presets = new[] { new[] { 12, 20 }, new[] { 28, 40 }, new[] { 45, 64 } }, MaxPl1 = 64, MaxPl2 = 90 };
    internal static readonly CpuClass H45 = new CpuClass { Name = "45 W (H-series)", Presets = new[] { new[] { 25, 45 }, new[] { 45, 90 }, new[] { 65, 107 } }, MaxPl1 = 90, MaxPl2 = 135 };
    internal static readonly CpuClass S65 = new CpuClass { Name = "65 W (desktop)", Presets = new[] { new[] { 35, 65 }, new[] { 65, 90 }, new[] { 90, 125 } }, MaxPl1 = 125, MaxPl2 = 180 };
    internal static readonly CpuClass S125 = new CpuClass { Name = "125 W (desktop)", Presets = new[] { new[] { 65, 125 }, new[] { 125, 180 }, new[] { 160, 220 } }, MaxPl1 = 200, MaxPl2 = 250 };
}

internal static class MacModels
{
    private static readonly Dictionary<string, MacModel> All = new Dictionary<string, MacModel>(StringComparer.OrdinalIgnoreCase);
    private static MacModel current;

    private static void Add(string id, string name, int fans, bool t2, bool touchBar, bool laptop, CpuClass cpu, bool precision)
    {
        All[id] = new MacModel { Id = id, Name = name, Fans = fans, T2 = t2, TouchBar = touchBar, Laptop = laptop, Cpu = cpu, PrecisionTrackpad = precision };
    }

    static MacModels()
    {
        // T2 Macs (2018–2020): Apple's Boot Camp drivers include a precision touchpad.
        Add("MacBookPro15,1", "MacBook Pro (15-inch, 2018–2019)", 2, true, true, true, CpuClass.H45, true);
        Add("MacBookPro15,2", "MacBook Pro (13-inch, 2018–2019, four Thunderbolt 3 ports)", 2, true, true, true, CpuClass.U28, true);
        Add("MacBookPro15,3", "MacBook Pro (15-inch, Vega graphics, 2018)", 2, true, true, true, CpuClass.H45, true);
        Add("MacBookPro15,4", "MacBook Pro (13-inch, 2019, two Thunderbolt 3 ports)", 1, true, true, true, CpuClass.U15, true);
        Add("MacBookPro16,1", "MacBook Pro (16-inch, 2019)", 2, true, true, true, CpuClass.H45, true);
        Add("MacBookPro16,2", "MacBook Pro (13-inch, 2020, four Thunderbolt 3 ports)", 2, true, true, true, CpuClass.U28, true);
        Add("MacBookPro16,3", "MacBook Pro (13-inch, 2020, two Thunderbolt 3 ports)", 1, true, true, true, CpuClass.U15, true);
        Add("MacBookPro16,4", "MacBook Pro (16-inch, Radeon Pro 5600M, 2019)", 2, true, true, true, CpuClass.H45, true);
        Add("MacBookAir8,1", "MacBook Air (Retina, 13-inch, 2018)", 1, true, false, true, CpuClass.Y7, true);
        Add("MacBookAir8,2", "MacBook Air (Retina, 13-inch, 2019)", 1, true, false, true, CpuClass.Y7, true);
        Add("MacBookAir9,1", "MacBook Air (Retina, 13-inch, 2020)", 1, true, false, true, CpuClass.Y10, true);
        Add("Macmini8,1", "Mac mini (2018)", 1, true, false, false, CpuClass.S65, false);
        Add("iMac20,1", "iMac (Retina 5K, 27-inch, 2020)", 1, true, false, false, CpuClass.S65, false);
        Add("iMac20,2", "iMac (Retina 5K, 27-inch, 2020, Core i9)", 1, true, false, false, CpuClass.S125, false);
        Add("iMacPro1,1", "iMac Pro (2017)", 2, true, false, false, null, false);
        Add("MacPro7,1", "Mac Pro (2019)", 4, true, false, false, null, false);

        // T1 Touch Bar MacBook Pros (2016–2017).
        Add("MacBookPro13,2", "MacBook Pro (13-inch, 2016, four Thunderbolt 3 ports)", 2, false, true, true, CpuClass.U28, false);
        Add("MacBookPro13,3", "MacBook Pro (15-inch, 2016)", 2, false, true, true, CpuClass.H45, false);
        Add("MacBookPro14,2", "MacBook Pro (13-inch, 2017, four Thunderbolt 3 ports)", 2, false, true, true, CpuClass.U28, false);
        Add("MacBookPro14,3", "MacBook Pro (15-inch, 2017)", 2, false, true, true, CpuClass.H45, false);
        Add("MacBookPro13,1", "MacBook Pro (13-inch, 2016, two Thunderbolt 3 ports)", 1, false, false, true, CpuClass.U15, false);
        Add("MacBookPro14,1", "MacBook Pro (13-inch, 2017, two Thunderbolt 3 ports)", 1, false, false, true, CpuClass.U15, false);
    }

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
    internal static MacModel Current
    {
        get
        {
            if (current != null) return current;
            string id = Identifier();
            MacModel known;
            if (All.TryGetValue(id, out known)) return current = known;
            bool laptop = id.StartsWith("MacBook", StringComparison.OrdinalIgnoreCase);
            return current = new MacModel { Id = id, Name = id, Fans = -1, Laptop = laptop, Cpu = null, PrecisionTrackpad = false };
        }
    }

    // Power limit presets for this Mac. Models not in the table get presets scaled from the
    // sustained limit the firmware set at boot (its rated TDP), once the service has read it.
    internal static double FirmwareTdp;
    internal static CpuClass Power
    {
        get
        {
            if (Current.Cpu != null) return Current.Cpu;
            double t = FirmwareTdp >= 5 && FirmwareTdp <= 250 ? FirmwareTdp : 28;
            Func<double, int> w = x => (int)Math.Max(5, Math.Round(x));
            return new CpuClass
            {
                Name = t.ToString("0") + " W (from firmware)",
                Presets = new[] { new[] { w(t * 0.6), w(t) }, new[] { w(t), w(t * 1.4) }, new[] { w(t * 1.3), w(t * 1.8) } },
                MaxPl1 = w(t * 1.6), MaxPl2 = w(t * 2.2)
            };
        }
    }
}
