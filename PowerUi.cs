using System;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

// Power presets and the CPU power (TDP) controls of the main panel.
// With the openbootcamp service running, presets set the CPU package power limits
// (PL1 sustained, PL2 burst). Without it they fall back to the Windows "maximum processor state".
internal sealed partial class ControlPanel
{
    private PowerState tdp;
    private bool tdpBusy;
    // Fallback (no service): index into ModeLimits for Quiet, Balanced, Turbo.
    private static readonly int[] FallbackModes = { 0, 1, 3 };
    // Turbo Boost is its own switch: Windows "processor performance boost mode" of the active plan.
    private Check boostCheck;
    private bool syncingBoost;

    private void BoostToggled()
    {
        if (syncingBoost || preview) return;
        try
        {
            ProcessorPower.SetBoost(boostCheck.Checked ? 2u : 0u);
            string ignored;
            if (boostCheck.Checked && power != null && (power.Ac < 100 || power.Dc < 100)) ApplyProcessorLimits(100, 100, out ignored);
            status.Text = boostCheck.Checked ? "Turbo Boost on." : "Turbo Boost off: the CPU stays at its " + BaseClock() + " base clock.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
        SyncBoost();
    }

    private void SyncBoost()
    {
        if (boostCheck == null) return;
        bool on = false;
        try { on = ProcessorPower.ReadBoost() != 0 && (power == null || (OnBattery ? power.Dc : power.Ac) >= 100); }
        catch (Exception) { }
        syncingBoost = true;
        boostCheck.Checked = on;
        syncingBoost = false;
    }

    private bool TdpReady { get { return tdp != null && tdp.Available; } }

    private async Task RefreshTdp()
    {
        if (tdpBusy) return;
        tdpBusy = true;
        int generation = tdpGeneration;
        PowerState read;
        try { read = await Task.Run((Func<PowerState>)PowerClient.Get); }
        finally { tdpBusy = false; }
        if (generation == tdpGeneration) tdp = read;   // a Set finished meanwhile: its result is newer
        if (read.Available && read.RatedTdp > 0 && MacModels.FirmwareTdp <= 0)
        {
            MacModels.FirmwareTdp = read.RatedTdp;   // unlisted Macs scale their presets from the CPU's rated power
            cpuSlider.Maximum = PowerPresets.MaxSustained;
            cpuSlider.Minimum = PowerPresets.MinWatts;
        }
        if (!IsDisposed) UpdatePowerUi();
    }

    private int CurrentPowerMode()
    {
        if (TdpReady)
            return PowerPresets.Match(tdp);
        if (power == null)
            return -1;
        for (int i = 0; i < FallbackModes.Length; i++)
        {
            uint[] l = ModeLimits[FallbackModes[i]];
            if (power.Ac == l[0] && power.Dc == l[1]) return i;
        }
        return 3;
    }

    private static string W(double watts)
    {
        return watts.ToString(watts < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " W";
    }

    private void UpdatePowerUi()
    {
        if (powerHeader == null) return;
        SyncBoost();
        int mode = CurrentPowerMode();
        string[] names = { "Quiet", "Balanced", "Turbo", "Custom" };
        powerHeader.Text = "Power: " + (mode < 0 ? "—" : names[mode]);
        for (int i = 0; i < modeTiles.Length; i++)
        {
            modeTiles[i].Selected = i == mode;
            modeTiles[i].Enabled = TdpReady || power != null || preview;
        }
        cpuSlider.Enabled = TdpReady && !tdpBusy;
        if (TdpReady)
        {
            if (!cpuSlider.Capture)
            {
                cpuSlider.Value = (int)Math.Max(cpuSlider.Minimum, Math.Min(cpuSlider.Maximum, Math.Round(tdp.Pl1)));
                cpuValue.Text = cpuSlider.Value + " W";
            }
            string now = tdp.Watts >= 0 ? "Now " + W(tdp.Watts) + "  ·  " : "";
            cpuHeader.SetDetail(now + "Burst " + W(tdp.Pl2));
        }
        else
        {
            cpuValue.Text = "— W";
            cpuHeader.SetDetail(preview ? "" : "Needs the openbootcamp service");
        }
    }

    private async Task SelectPowerMode(int mode)
    {
        if (mode == 3)
        {
            ShowPowerCustom();
            return;
        }
        string[] names = PowerPresets.Names;
        if (preview)
        {
            for (int i = 0; i < modeTiles.Length; i++) modeTiles[i].Selected = i == mode;
            powerHeader.Text = "Power: " + names[mode];
            return;
        }
        if (TdpReady)
        {
            int[] l = PowerPresets.Limits[mode];
            if (!await SetTdp(l[0], l[1])) return;
            // Let the power limits do the work; don't also cap the processor state.
            string ignored;
            if (power != null && (power.Ac != 100 || power.Dc != 100)) ApplyProcessorLimits(100, 100, out ignored);
            status.Text = names[mode] + ": " + l[0] + " W sustained, " + l[1] + " W burst.";
        }
        else
        {
            uint[] l = ModeLimits[FallbackModes[mode]];
            string error;
            if (!ApplyProcessorLimits(l[0], l[1], out error)) { status.Text = error; return; }
            status.Text = names[mode] + " applied (CPU max state " + l[0] + " % / " + l[1] + " %). "
                + (tdp != null && tdp.Error != null ? "Watt limits unavailable: " + tdp.Error : "");
        }
        if (mode == 2 && coolingReady && fanMode == 0)   // never replace a running curve with the short boost
            await SelectFanMode(1);
        else if (mode != 2 && fanMode == 1)
            await SelectFanMode(0);
    }

    private int tdpGeneration;

    private async Task<bool> SetTdp(double pl1, double pl2)
    {
        tdpGeneration++;
        tdpBusy = true;
        UpdatePowerUi();
        PowerState result;
        try { result = await Task.Run(() => PowerClient.Set(pl1, pl2)); }
        finally { tdpBusy = false; }
        if (result.Available) tdp = result;
        else status.Text = result.Error ?? "Could not set the power limits.";
        if (!IsDisposed) UpdatePowerUi();
        return result.Available;
    }

    private async Task ApplyCpuSlider()
    {
        if (preview || !TdpReady) return;
        int pl1 = cpuSlider.Value;
        int pl2 = (int)Math.Max(pl1, Math.Min(PowerPresets.MaxWatts, Math.Round(pl1 * 1.4)));
        if (await SetTdp(pl1, pl2))
            status.Text = "CPU power limit: " + pl1 + " W sustained, " + pl2 + " W burst.";
    }

    private void ShowPowerCustom()
    {
        using (Form dialog = Theme.NewWindow("Custom power", 380, 360))
        {
            const int M = 20, Wd = 340;
            int y = 16;
            Place(dialog, new Header("", "CPU power limits"), M, y, Wd, 30);
            y += 40;
            Func<string, int, int, int, Tuple<Slider, Caption>> row = (title, min, max, value) =>
            {
                Place(dialog, new Caption(title, 10.5f), M, y, Wd - 70, 24);
                var v = Place(dialog, new Caption(value + " W", 10.5f, null, true), M + Wd - 70, y, 70, 24);
                v.TextAlign = ContentAlignment.MiddleRight;
                y += 26;
                var s = Place(dialog, new Slider { Minimum = min, Maximum = max, Value = value, AccessibleName = title }, M - 4, y, Wd + 8, 28);
                s.ValueChanged += delegate { v.Text = s.Value + " W"; };
                y += 40;
                return Tuple.Create(s, v);
            };
            int cur1 = TdpReady ? (int)Math.Round(tdp.Pl1) : PowerPresets.Limits[1][0], cur2 = TdpReady ? (int)Math.Round(tdp.Pl2) : PowerPresets.Limits[1][1];
            var sustained = row("Sustained (PL1)", PowerPresets.MinWatts, PowerPresets.MaxSustained, Math.Max(PowerPresets.MinWatts, Math.Min(PowerPresets.MaxSustained, cur1))).Item1;
            var burst = row("Burst (PL2)", PowerPresets.MinWatts, PowerPresets.MaxWatts, Math.Max(PowerPresets.MinWatts, Math.Min(PowerPresets.MaxWatts, cur2))).Item1;
            sustained.ValueChanged += delegate { if (burst.Value < sustained.Value) burst.Value = sustained.Value; };
            burst.ValueChanged += delegate { if (burst.Value < sustained.Value) sustained.Value = burst.Value; };
            Place(dialog, new Caption("Range: " + MacModels.Power.RangeSource + ". " + "The CPU runs up to Burst for a short time, then holds Sustained. "
                + "Heat still limits it; fans follow the CPU temperature.", 9f, Theme.Muted), M, y, Wd, 74);
            y += 84;
            var reset = Place(dialog, new FlatButton("", "Apple default"), M, y, (Wd - 8) / 2, 38);
            var apply = Place(dialog, new FlatButton("", "Apply", true), M + (Wd + 8) / 2, y, (Wd - 8) / 2, 38);
            sustained.Enabled = burst.Enabled = apply.Enabled = reset.Enabled = TdpReady && !preview;
            if (!TdpReady && !preview)
                status.Text = tdp != null && tdp.Error != null ? "Watt limits unavailable: " + tdp.Error : "Watt limits need the openbootcamp service.";
            apply.Click += async delegate
            {
                apply.Enabled = false;
                if (await SetTdp(sustained.Value, burst.Value))
                {
                    status.Text = "Custom: " + sustained.Value + " W sustained, " + burst.Value + " W burst.";
                    if (!dialog.IsDisposed) dialog.Close();
                }
                else if (!dialog.IsDisposed) apply.Enabled = true;
            };
            reset.Click += async delegate
            {
                reset.Enabled = false;
                PowerState r = await Task.Run((Func<PowerState>)PowerClient.Reset);
                if (r.Available) { tdp = r; status.Text = "Apple's default limits restored (" + W(r.Pl1) + " / " + W(r.Pl2) + ")."; if (!dialog.IsDisposed) dialog.Close(); }
                else { status.Text = r.Error; if (!dialog.IsDisposed) reset.Enabled = true; }
                if (!IsDisposed) UpdatePowerUi();
            };
            Theme.ShowScaled(dialog, this);
        }
    }
}

internal sealed partial class ControlPanel
{
    private static string baseClock;

    // The CPU's rated (base) clock, e.g. "2.3 GHz", from the processor's nominal frequency.
    private static string BaseClock()
    {
        if (baseClock != null) return baseClock;
        using (var cpu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            object mhz = cpu == null ? null : cpu.GetValue("~MHz");
            return baseClock = mhz is int && (int)mhz > 0 ? ((int)mhz / 1000.0).ToString("0.0#") + " GHz" : "rated";
        }
    }
}
