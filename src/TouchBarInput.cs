using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HidSharp;
using HidSharp.Reports;
using HidSharp.Reports.Input;

// Reads the Touch Bar digitizer and reports the first finger continuously:
// touched(true, x) while a finger is down (x from 0 at the left edge to 1 at the right), touched(false, NaN) on lift.
internal sealed class TouchBarInput : IDisposable
{
    // Digitizer report layout adapted from DFRContentHost.
    // Copyright (c) Bingxing Wang. MIT license, see bundled notice.
    private const uint Finger = 0x000D0038;
    private const uint Contact = 0x000D0033;
    private const uint X = 0x00010030;
    private readonly HidStream stream;
    private readonly HidDeviceInputReceiver receiver;
    private readonly DeviceItemInputParser parser;
    private readonly byte[] reportBuffer;
    private readonly Action<bool, double> touched;
    private volatile bool disposed;
    private bool down;

    private TouchBarInput(HidStream stream, ReportDescriptor descriptor, DeviceItem collection,
        int reportSize, Action<bool, double> touched)
    {
        this.stream = stream;
        this.touched = touched;
        reportBuffer = new byte[reportSize];
        parser = collection.CreateDeviceItemInputParser();
        receiver = descriptor.CreateHidDeviceInputReceiver();
        receiver.Received += ReadReports;
        receiver.Start(stream);
    }

    internal static TouchBarInput Open(Action<bool, double> touched)
    {
        bool matched = false;
        foreach (HidDevice device in DeviceList.Local.GetHidDevices(0x05AC, 0x8302))
        {
            ReportDescriptor descriptor = device.GetReportDescriptor();
            var collection = descriptor.DeviceItems.FirstOrDefault(item => item.InputReports.Any(report =>
                report.DataItems.Any(data => data.Usages.GetAllValues().Contains(Finger)) &&
                report.DataItems.Any(data => data.Usages.GetAllValues().Contains(X))));
            if (collection == null)
                continue;

            matched = true;
            HidStream stream;
            if (!device.TryOpen(out stream))
                continue;

            try { return new TouchBarInput(stream, descriptor, collection, device.GetMaxInputReportLength(), touched); }
            catch { stream.Dispose(); throw; }
        }
        throw new IOException(matched ? "Windows could not open the Touch Bar digitizer."
            : "Touch Bar digitizer interface unavailable.");
    }

    internal bool Running { get { return !disposed && receiver.IsRunning; } }

    private void ReadReports(object sender, EventArgs args)
    {
        Report report;
        while (!disposed && receiver.TryRead(reportBuffer, 0, out report))
        {
            if (!parser.TryParseReport(reportBuffer, 0, report))
                continue;

            bool recognized = false;
            double? position = null;
            for (int index = 0; index + 3 < parser.ValueCount; index++)
            {
                if (!parser.GetValue(index).Usages.Contains(Finger))
                    continue;

                var contact = parser.GetValue(index + 1);
                var horizontal = parser.GetValue(index + 3);
                if (!contact.Usages.Contains(Contact) || !horizontal.Usages.Contains(X))
                    continue;

                recognized = true;
                if (contact.GetPhysicalValue() == 0)
                    continue;

                double width = horizontal.DataItem.PhysicalMaximum - horizontal.DataItem.PhysicalMinimum;
                if (width > 0 && !position.HasValue)
                    position = (horizontal.GetPhysicalValue() - horizontal.DataItem.PhysicalMinimum) / width;
            }

            if (!recognized)
                continue;
            try
            {
                if (position.HasValue)
                {
                    down = true;
                    touched(true, Math.Max(0, Math.Min(1, position.Value)));
                }
                else if (down)
                {
                    down = false;
                    touched(false, Double.NaN);
                }
            }
            catch (Exception ex) { Trace.WriteLine("Touch Bar input handler: " + ex); }
        }
    }

    public void Dispose()
    {
        disposed = true;
        receiver.Received -= ReadReports;
        stream.Dispose();
    }
}

internal enum TouchBarKind { Blank, Tap, Repeat, Slider, Widget, Layer }

internal static class TouchBarActions
{
    // Numbers 0-24 are stored in version 1 layout files and must not change.
    internal const int None = 0, Esc = 1, Mute = 2, VolumeDown = 3, VolumeUp = 4, PlayPause = 5, Previous = 6, Next = 7,
        F1 = 8, F12 = 19, TaskView = 20, Search = 21, Desktop = 22, Calculator = 23, Screenshot = 24, LegacyLast = 24,
        BrightnessDown = 25, BrightnessUp = 26, VolumeSlider = 27, BrightnessSlider = 28, Lock = 29, Emoji = 30,
        Notifications = 31, Clock = 32, Battery = 33, Open = 34, Shortcut = 35, FnLayer = 36, App = 37, Website = 38,
        KeyboardDown = 39, KeyboardUp = 40, KeyboardSlider = 41;

    private static readonly ushort[] Keys = { 0, 0x1B, 0xAD, 0xAE, 0xAF, 0xB3, 0xB1, 0xB0,
        0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B };
    internal static readonly string[] Names = { "No action", "Esc", "Mute", "Volume down", "Volume up",
        "Play / pause", "Previous track", "Next track", "F1", "F2", "F3", "F4", "F5", "F6",
        "F7", "F8", "F9", "F10", "F11", "F12",
        "Task View", "Search", "Show Desktop", "Calculator", "Screenshot",
        "Brightness down", "Brightness up", "Volume slider", "Brightness slider", "Lock", "Emoji",
        "Notifications", "Clock", "Battery", "Open", "Shortcut", "Function keys", "openbootcamp", "Website",
        "Keyboard brightness down", "Keyboard brightness up", "Keyboard brightness slider" };

    // Short captions and Segoe MDL2 glyphs for drawing keys (null glyph = text-only key).
    internal static readonly string[] Captions = { "Space", "esc", "Mute", "Volume –", "Volume +", "Play / Pause",
        "Previous", "Next", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "Task View", "Search", "Desktop", "Calculator", "Screenshot",
        "Brightness –", "Brightness +", "Volume Slider", "Brightness Slider", "Lock", "Emoji",
        "Notifications", "Clock", "Battery", "Open…", "Shortcut…", "fn", "openbootcamp", "Website…",
        "Keyboard –", "Keyboard +", "Keyboard Slider" };
    internal static readonly string[] Glyphs = { null, null, "", "", "", "",
        "", "", null, null, null, null, null, null, null, null, null, null, null, null,
        "", "", "", "", "",
        "", "", "", "", "", "",
        "", "\uE823", "", "", "", null, null, "\uE774",
        "\uE765", "\uE765", "\uE765" };

    private const ushort Win = 0x5B, Shift = 0x10;
    private static readonly Dictionary<int, ushort[]> Combos = new Dictionary<int, ushort[]>
    {
        { TaskView, new ushort[] { Win, 0x09 } }, { Search, new ushort[] { Win, 0x53 } }, { Desktop, new ushort[] { Win, 0x44 } },
        { Screenshot, new ushort[] { Win, Shift, 0x53 } }, { Emoji, new ushort[] { Win, 0xBE } }, { Notifications, new ushort[] { Win, 0x41 } }
    };

    internal static int Find(string name)
    {
        for (int i = 0; i < Names.Length; i++)
            if (String.Equals(Names[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    internal static TouchBarKind Kind(int action)
    {
        switch (action)
        {
            case None: return TouchBarKind.Blank;
            case VolumeDown: case VolumeUp: case BrightnessDown: case BrightnessUp: case KeyboardDown: case KeyboardUp: return TouchBarKind.Repeat;
            case VolumeSlider: case BrightnessSlider: case KeyboardSlider: return TouchBarKind.Slider;
            case Clock: case Battery: return TouchBarKind.Widget;
            case FnLayer: return TouchBarKind.Layer;
            default: return TouchBarKind.Tap;
        }
    }

    internal static float GlyphScale(int action)
    {
        return action == BrightnessDown ? 0.72f : 1f;
    }

    internal static bool NeedsArgument(int action)
    {
        return action == Open || action == Shortcut || action == Website;
    }

    // Runs an action. Safe to call from any thread.
    internal static void Press(int action, string argument)
    {
        ushort[] combo;
        if (Combos.TryGetValue(action, out combo))
        {
            SendKeys(combo);
            return;
        }
        switch (action)
        {
            case Calculator: Start("calc.exe"); return;
            case App:   // shows the window, or hides it to the tray when it is already showing
                if (Process.GetCurrentProcess().SessionId == 0) return;   // nothing to open before sign-in
                try { using (var toggle = System.Threading.EventWaitHandle.OpenExisting(@"Local\openbootcamp.toggle")) toggle.Set(); }
                catch (Exception) { Start(System.Windows.Forms.Application.ExecutablePath); }
                return;
            case Lock: LockWorkStation(); return;
            case BrightnessDown: DisplayBrightness.Step(-6); return;
            case BrightnessUp: DisplayBrightness.Step(6); return;
            case KeyboardDown: KeyboardBacklight.Step(-1 / 16f); return;
            case KeyboardUp: KeyboardBacklight.Step(1 / 16f); return;
            case Open: if (!String.IsNullOrEmpty(argument)) Start(argument); return;
            case Website: { string url = SiteIcons.Normalize(argument); if (url != null) Start(url); return; }
            case Shortcut:
                ushort[] keys = ParseShortcut(argument);
                if (keys != null) SendKeys(keys);
                return;
        }
        if (action <= 0 || action >= Keys.Length)
            return;

        ushort key = Keys[action];
        uint flags = key >= 0xAD && key <= 0xB3 ? 1u : 0u;
        var inputs = new[]
        {
            new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = key, Flags = flags } } },
            new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = key, Flags = flags | 2u } } }
        };
        int size = Marshal.SizeOf(typeof(Input));
        if (SendInput(2, inputs, size) == 1)
            SendInput(1, new[] { inputs[1] }, size);
    }

    private static void Start(string target)
    {
        try { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } }
        catch (Exception ex) { Trace.WriteLine("Touch Bar could not open " + target + ": " + ex.Message); }
    }

    // "Ctrl+Shift+T", "Win+Shift+S", "Alt+F4". Returns virtual-key codes, modifiers first, or null.
    internal static ushort[] ParseShortcut(string text)
    {
        if (String.IsNullOrEmpty(text) || text.Length > 64)
            return null;
        var keys = new List<ushort>();
        bool main = false;
        foreach (string raw in text.Split('+'))
        {
            string part = raw.Trim().ToLowerInvariant();
            if (part.Length == 0) return null;
            ushort code;
            switch (part)
            {
                case "ctrl": case "control": code = 0x11; break;
                case "shift": code = 0x10; break;
                case "alt": code = 0x12; break;
                case "win": case "windows": code = Win; break;
                case "esc": code = 0x1B; break;
                case "del": code = 0x2E; break;
                case "backspace": code = 0x08; break;
                case "pgup": code = 0x21; break;
                case "pgdn": code = 0x22; break;
                case "enter": code = 0x0D; break;
                case "space": code = 0x20; break;
                case "tab": code = 0x09; break;
                case "plus": code = 0xBB; break;
                case "minus": code = 0xBD; break;
                case "comma": code = 0xBC; break;
                case "period": case ".": code = 0xBE; break;
                default:
                    if (main) return null;
                    System.Windows.Forms.Keys parsed;
                    if (part.Length == 1 && Char.IsLetterOrDigit(part[0]))
                        code = (ushort)Char.ToUpperInvariant(part[0]);
                    else if (Enum.TryParse(raw.Trim(), true, out parsed) && (int)parsed > 0 && (int)parsed < 0xFF
                        && !Char.IsDigit(raw.Trim()[0]))
                        code = (ushort)parsed;
                    else
                        return null;
                    main = true;
                    break;
            }
            if (code == 0x11 || code == 0x10 || code == 0x12 || code == Win)
            {
                if (main || keys.Contains(code)) return null;
            }
            else main = true;
            keys.Add(code);
        }
        return main ? keys.ToArray() : null;
    }

    private static bool Extended(ushort key)
    {
        // Navigation keys and the right-hand modifiers need the extended flag to reach programs correctly.
        return (key >= 0x21 && key <= 0x28) || key == 0x2D || key == 0x2E || key == Win || key == 0x2C || key == 0x6F;
    }

    private static void SendKeys(ushort[] combo)
    {
        var sequence = new Input[combo.Length * 2];
        for (int i = 0; i < combo.Length; i++)
        {
            uint extended = Extended(combo[i]) ? 1u : 0u;
            sequence[i] = new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = combo[i], Flags = extended } } };
            sequence[sequence.Length - 1 - i] = new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = combo[i], Flags = extended | 2u } } };
        }
        int size = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput((uint)sequence.Length, sequence, size);
        // If Windows blocked part of the sequence, release whatever was pressed so no key stays down.
        if (sent < sequence.Length && sent > 0)
            for (int i = (int)Math.Min(sent, combo.Length) - 1; i >= 0; i--)
                SendInput(1, new[] { sequence[sequence.Length - 1 - i] }, size);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputValue Value; }
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct InputValue { [FieldOffset(0)] internal KeyboardInput Keyboard; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal IntPtr ExtraInfo;
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}

// Built-in display brightness through the WMI monitor classes (0-100).
internal static class DisplayBrightness
{
    private static readonly object Sync = new object();

    // Windows' brightness setting (what its own slider shows) is kept in the active power plan, one
    // value for mains and one for battery. With adaptive brightness on, the panel's actual level (what
    // WMI reports) follows the room's light and differs from it, so the setting is what is read and
    // written; WMI only when the power plan can't be used.
    private static readonly Guid VideoGroup = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid BrightnessSetting = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");

    internal static int Read()
    {
        int level;
        if (ReadPlan(out level)) return level;
        return ReadPanel();
    }

    private static bool OnBattery()
    {
        PowerStatus s;
        return GetSystemPowerStatus(out s) && s.ACLineStatus == 0;
    }

    private static bool ReadPlan(out int level)
    {
        level = 0;
        IntPtr scheme;
        if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return false;
        try
        {
            Guid group = VideoGroup, setting = BrightnessSetting;
            uint value;
            uint r = OnBattery() ? PowerReadDCValueIndex(IntPtr.Zero, scheme, ref group, ref setting, out value)
                                 : PowerReadACValueIndex(IntPtr.Zero, scheme, ref group, ref setting, out value);
            if (r != 0 || value > 100) return false;
            level = (int)value;
            return true;
        }
        finally { LocalFree(scheme); }
    }

    private static bool WritePlan(int level)
    {
        IntPtr scheme;
        if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return false;
        try
        {
            Guid group = VideoGroup, setting = BrightnessSetting;
            uint r = OnBattery() ? PowerWriteDCValueIndex(IntPtr.Zero, scheme, ref group, ref setting, (uint)level)
                                 : PowerWriteACValueIndex(IntPtr.Zero, scheme, ref group, ref setting, (uint)level);
            // Re-applying the active plan is what makes Windows use the new value (as its own slider does).
            return r == 0 && PowerSetActiveScheme(IntPtr.Zero, scheme) == 0;
        }
        finally { LocalFree(scheme); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    private static int ReadPanel()
    {
        lock (Sync)
            using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
            using (var rows = searcher.Get())
                foreach (ManagementObject row in rows)
                    using (row)
                        return Convert.ToInt32(row["CurrentBrightness"]);
        throw new InvalidOperationException("Windows does not report a brightness control for this display.");
    }

    internal static void Set(int level)
    {
        level = Math.Max(0, Math.Min(100, level));
        lock (Sync)
        {
            try { if (WritePlan(level)) return; } catch (Exception) { }
        }
        lock (Sync)
            using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
            using (var rows = searcher.Get())
                foreach (ManagementObject row in rows)
                    using (row)
                    {
                        row.InvokeMethod("WmiSetBrightness", new object[] { 0u, (byte)level });
                        return;
                    }
    }

    internal static void Step(int delta)
    {
        try { Set(Read() + delta); }
        catch (Exception ex) { Trace.WriteLine("Brightness: " + ex.Message); }
    }
}

// Default playback device volume through Core Audio (0..1).
internal static class SystemVolume
{
    internal static float Read()
    {
        using (var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator())
        using (var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
            return device.AudioEndpointVolume.Mute ? 0 : device.AudioEndpointVolume.MasterVolumeLevelScalar;
    }

    internal static void Set(float level)
    {
        level = Math.Max(0, Math.Min(1, level));
        using (var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator())
        using (var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
        {
            device.AudioEndpointVolume.MasterVolumeLevelScalar = level;
            if (device.AudioEndpointVolume.Mute != (level == 0))
                device.AudioEndpointVolume.Mute = level == 0;
        }
    }
}

internal static class EmbeddedDependencies
{
    internal static void Register()
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != "HidSharp" && name != "NAudio.Core" && name != "NAudio.Wasapi")
                return null;

            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("T2Control." + name + ".dll"))
            using (var bytes = new MemoryStream())
            {
                source.CopyTo(bytes);
                return Assembly.Load(bytes.ToArray());
            }
        };
    }
}
