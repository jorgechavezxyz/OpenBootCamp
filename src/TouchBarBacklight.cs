using System;
using System.IO;
using System.Linq;
using HidSharp;
using HidSharp.Reports;

internal enum TouchBarBacklightMode : byte
{
    Full = 1,
    IdleDim = 2,
    Dim = 3,
    Off = 4
}

internal sealed class TouchBarBacklight : IDisposable
{
    private const byte ReportId = 1;
    private const byte SetModeSelector = 1;
    private readonly HidStream stream;
    private readonly int reportLength;

    private TouchBarBacklight(HidStream stream, int reportLength)
    {
        this.stream = stream;
        this.reportLength = reportLength;
    }

    internal static TouchBarBacklight Open()
    {
        foreach (var device in DeviceList.Local.GetHidDevices(0x05AC, 0x8102))
        {
            bool supported = device.GetReportDescriptor().DeviceItems.Any(item =>
                item.Usages.GetAllValues().Contains(0xFF120001u) && item.FeatureReports.Any(report =>
                    report.ReportID == ReportId && report.DataItems.Count >= 2 &&
                    IsModeField(report.DataItems[0], 0xFF120020u) &&
                    IsModeField(report.DataItems[1], 0xFF120021u)));
            if (!supported)
                continue;

            int length = device.GetMaxFeatureReportLength();
            HidStream opened;
            if (length >= 3 && device.TryOpen(out opened))
                return new TouchBarBacklight(opened, length);
        }
        throw new IOException("Touch Bar brightness control is unavailable.");
    }

    private static bool IsModeField(DataItem item, uint usage)
    {
        return item.ElementBits == 8 && item.ElementCount == 1 && item.Usages.GetAllValues().Contains(usage);
    }

    private byte[] ReadModeReport()
    {
        var report = new byte[reportLength];
        report[0] = ReportId;
        stream.GetFeature(report);
        if (report[0] != ReportId || report[2] < 1 || report[2] > 4)
            throw new IOException("The Touch Bar returned an unexpected brightness mode.");
        return report;
    }

    internal TouchBarBacklightMode ReadMode()
    {
        return (TouchBarBacklightMode)ReadModeReport()[2];
    }

    internal void SetMode(TouchBarBacklightMode mode)
    {
        if (mode < TouchBarBacklightMode.Full || mode > TouchBarBacklightMode.Off)
            throw new ArgumentOutOfRangeException("mode");

        // Keep the other fields from the current report. Selector 1 changes the mode.
        byte[] report = ReadModeReport();
        report[1] = SetModeSelector;
        report[2] = (byte)mode;
        stream.SetFeature(report);
        if (ReadMode() != mode)
            throw new IOException("The Touch Bar did not report the requested brightness mode.");
    }

    public void Dispose()
    {
        stream.Dispose();
    }
}
