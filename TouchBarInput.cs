using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HidSharp;
using HidSharp.Reports;
using HidSharp.Reports.Input;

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
    private readonly Action<double> tapped;
    private volatile bool disposed;
    private bool armed = true;

    private TouchBarInput(HidStream stream, ReportDescriptor descriptor, DeviceItem collection,
        int reportSize, Action<double> tapped)
    {
        this.stream = stream;
        this.tapped = tapped;
        reportBuffer = new byte[reportSize];
        parser = collection.CreateDeviceItemInputParser();
        receiver = descriptor.CreateHidDeviceInputReceiver();
        receiver.Received += ReadReports;
        receiver.Start(stream);
    }

    internal static TouchBarInput Open(Action<double> touched)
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

    private void ReadReports(object sender, EventArgs args)
    {
        Report report;
        while (!disposed && receiver.TryRead(reportBuffer, 0, out report))
        {
            if (!parser.TryParseReport(reportBuffer, 0, report))
                continue;

            bool recognized = false;
            bool pressed = false;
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

                pressed = true;
                double width = horizontal.DataItem.PhysicalMaximum - horizontal.DataItem.PhysicalMinimum;
                if (width > 0 && !position.HasValue)
                    position = (horizontal.GetPhysicalValue() - horizontal.DataItem.PhysicalMinimum) / width;
            }

            if (!recognized)
                continue;
            if (!pressed)
                armed = true;
            else if (armed)
            {
                armed = false;
                if (position >= 0 && position <= 1)
                    tapped(position.Value);
            }
        }
    }

    public void Dispose()
    {
        disposed = true;
        receiver.Received -= ReadReports;
        stream.Dispose();
    }
}

internal static class TouchBarActions
{
    internal static readonly ushort[] Keys = { 0, 0x1B, 0xAD, 0xAE, 0xAF, 0xB3, 0xB1, 0xB0,
        0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B };
    internal static readonly string[] Names = { "No action", "Esc", "Mute", "Volume down", "Volume up",
        "Play / pause", "Previous track", "Next track", "F1", "F2", "F3", "F4", "F5", "F6",
        "F7", "F8", "F9", "F10", "F11", "F12",
        "Task View", "Search", "Show Desktop", "Calculator", "Screenshot" };

    // Short captions and Segoe MDL2 glyphs for drawing keys (null glyph = text-only key).
    internal static readonly string[] Captions = { "", "esc", "Mute", "Volume –", "Volume +", "Play / Pause",
        "Previous", "Next", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "Task View", "Search", "Desktop", "Calculator", "Screenshot" };
    internal static readonly string[] Glyphs = { null, null, "", "", "", "",
        "", "", null, null, null, null, null, null, null, null, null, null, null, null,
        "", "", "", "", "" };

    private const ushort Win = 0x5B, Shift = 0x10;
    private static readonly ushort[][] Combos =
    {
        new ushort[] { Win, 0x09 }, new ushort[] { Win, 0x53 }, new ushort[] { Win, 0x44 }, null,
        new ushort[] { Win, Shift, 0x53 }
    };

    internal static int TileAt(double position, int count)
    {
        if (Double.IsNaN(position) || position < 0 || position > 1 || count < 1)
            return -1;
        return Math.Min(count - 1, (int)(position * count));
    }

    internal static void Press(int action)
    {
        if (action >= Keys.Length && action < Names.Length)
        {
            ushort[] combo = Combos[action - Keys.Length];
            if (combo == null)
            {
                try { using (System.Diagnostics.Process.Start("calc.exe")) { } }
                catch (Exception) { }
                return;
            }
            var sequence = new Input[combo.Length * 2];
            for (int i = 0; i < combo.Length; i++)
            {
                sequence[i] = new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = combo[i] } } };
                sequence[sequence.Length - 1 - i] = new Input { Type = 1, Value = new InputValue { Keyboard = new KeyboardInput { Key = combo[i], Flags = 2u } } };
            }
            SendInput((uint)sequence.Length, sequence, Marshal.SizeOf(typeof(Input)));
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
