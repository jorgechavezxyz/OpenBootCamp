using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// The DFRDisplayKm framebuffer interface (IOCTL_DFR_UPDATE_FRAMEBUFFER) and the encoding it expects.
// Frame layout: an 8-byte region (x, y, width, height as UINT16), the pixel format, a flip flag,
// then 3 bytes per pixel, column by column from the left, each column from the bottom row up.
internal static class TouchBarDisplay
{
    // 2170 x 60 on Macs with a Touch Bar esc key; 2008 x 60 (1004 pt) on the 16-inch 2019 and
    // 13-inch 2020, which have a physical esc key and a shorter panel. The display reports its size,
    // and the serial and WinUSB paths check it against this.
    internal static readonly int Width = MacModels.PhysicalEscape ? 2008 : 2170;
    internal const int Height = 60;
    internal const int HeaderSize = 16;
    internal const int ColumnBytes = Height * 3;
    internal static readonly int FrameBytes = HeaderSize + Width * ColumnBytes;
    internal const uint UpdateFrame = 0x8086a004;
    internal const uint ClearFrame = 0x8086a008;
    internal const uint QueryFnKey = 0x80866010;   // CTL_CODE(0x8086, 0x804, METHOD_BUFFERED, FILE_READ_DATA)
    private const uint PixelFormat = 0x52474241;
    private const uint BufferSmall = 0x1A;
    internal static readonly Guid Interface = new Guid("2003cacd-9e7c-477c-ab06-a5a8bbb1a63e");

    internal static string Find()
    {
        return FindInterface(Interface) ?? TouchBarSerial.Find() ?? FindInterface(TouchBarWinUsb.Interface);
    }

    // True for the DFRDisplayKm interface, which also offers clear and Fn-key IOCTLs.
    internal static bool IsKernelDriver(string path)
    {
        return path.EndsWith(Interface.ToString("B"), StringComparison.OrdinalIgnoreCase);
    }

    // Every present interface of a class.
    internal static string[] FindInterfaces(Guid id)
    {
        uint result;
        do
        {
            uint length;
            result = CM_Get_Device_Interface_List_Size(out length, ref id, null, 0);
            if (result != 0)
                break;
            var paths = new char[length];
            result = CM_Get_Device_Interface_List(ref id, null, paths, length, 0);
            if (result == 0)
                return new string(paths).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        } while (result == BufferSmall);
        throw new InvalidOperationException("Windows device discovery error 0x" + result.ToString("X") + ".");
    }

    internal static bool IsWinUsb(string path)
    {
        return path.EndsWith(TouchBarWinUsb.Interface.ToString("B"), StringComparison.OrdinalIgnoreCase);
    }

    internal static string FindInterface(Guid id)
    {
        uint result;
        do
        {
            uint length;
            result = CM_Get_Device_Interface_List_Size(out length, ref id, null, 0);
            if (result != 0)
                break;

            var paths = new char[length];
            result = CM_Get_Device_Interface_List(ref id, null, paths, length, 0);
            if (result == 0)
            {
                int end = Array.IndexOf(paths, '\0');
                return end > 0 ? new string(paths, 0, end) : null;
            }
        } while (result == BufferSmall);

        throw new InvalidOperationException("Windows device discovery error 0x" + result.ToString("X") + ".");
    }

    // Encodes a Width x 60 image into a complete frame (header and pixels).
    internal static byte[] Encode(Bitmap image)
    {
        var frame = new byte[FrameBytes];
        Encode(image, frame);
        return frame;
    }

    // Encodes into an existing frame buffer of FrameBytes, with one bulk copy of the bitmap.
    [ThreadStatic] private static byte[] scratch;

    internal static void Encode(Bitmap image, byte[] frame)
    {
        if (image.Width != Width || image.Height != Height)
            throw new ArgumentException("Unexpected Touch Bar frame size.", "image");
        if (frame.Length < FrameBytes)
            throw new ArgumentException("Frame buffer too small.", "frame");
        WriteHeader(frame, 0, Width);
        BitmapData data = image.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            // One scratch buffer per thread (about 390 KB) instead of a new large-object array every frame.
            byte[] pixels = scratch;
            if (pixels == null || pixels.Length < stride * Height) scratch = pixels = new byte[stride * Height];
            // Copy row by row so a bottom-up bitmap (negative stride) is handled the same way.
            for (int y = 0; y < Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, Width * 3);
            int o = HeaderSize;
            for (int x = 0; x < Width; x++)
            {
                int column = x * 3;
                for (int y = Height - 1; y >= 0; y--)
                {
                    int s = y * stride + column;   // 24bpp memory order is B, G, R
                    frame[o++] = pixels[s + 2];
                    frame[o++] = pixels[s + 1];
                    frame[o++] = pixels[s];
                }
            }
        }
        finally { image.UnlockBits(data); }
    }

    // Header for a run of whole columns starting at column x.
    internal static void WriteHeader(byte[] buffer, int x, int columns)
    {
        WriteUInt16(buffer, 0, x);
        WriteUInt16(buffer, 2, 0);
        WriteUInt16(buffer, 4, columns);
        WriteUInt16(buffer, 6, Height);
        WriteUInt32(buffer, 8, PixelFormat);
        WriteUInt32(buffer, 12, 0);
    }

    private static void WriteUInt16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
    private static void WriteUInt32(byte[] b, int o, uint v) { for (int i = 0; i < 4; i++) b[o + i] = (byte)(v >> (8 * i)); }

    // One-shot send, used by the WinUSB development path and diagnostics.
    internal static void Send(string path, byte[] frame)
    {
        if (IsWinUsb(path)) { TouchBarWinUsb.Send(path, frame); return; }
        using (var device = Open(path, GenericWrite))
            Control(device, frame == null ? ClearFrame : UpdateFrame, frame, frame == null ? 0 : frame.Length);
    }

    internal const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;

    internal static SafeFileHandle Open(string path, uint access, uint flags = 0)
    {
        SafeFileHandle device = CreateFile(path, access, 3, IntPtr.Zero, 3, flags, IntPtr.Zero);
        if (device.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            device.Dispose();
            throw new Win32Exception(error);
        }
        return device;
    }

    internal static void Control(SafeFileHandle device, uint code, byte[] input, int length)
    {
        int returned;
        if (!DeviceIoControl(device, code, input, length, IntPtr.Zero, 0, out returned, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static extern uint CM_Get_Device_Interface_List_Size(out uint length, ref Guid guid, string device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static extern uint CM_Get_Device_Interface_List(ref Guid guid, string device,
        [Out] char[] buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint command, byte[] input,
        int inputLength, IntPtr output, int outputLength, out int bytesReturned, IntPtr overlapped);
}

// A long-lived connection to the display. Not thread-safe: one render thread owns it.
// The driver handles frame requests without serializing them, so they must never overlap.
internal sealed class TouchBarFrameChannel : IDisposable
{
    private readonly string path;
    private readonly bool winUsb;
    private SafeFileHandle device;
    private TouchBarSerial serial;
    private readonly byte[] last = new byte[TouchBarDisplay.FrameBytes];
    private readonly byte[] region = new byte[TouchBarDisplay.FrameBytes];
    private bool haveLast;
    internal int LastColumns;   // columns sent by the last call (0 = nothing changed)

    internal TouchBarFrameChannel(string path)
    {
        this.path = path;
        winUsb = TouchBarDisplay.IsWinUsb(path);
        if (TouchBarSerial.IsSerial(path))
            serial = new TouchBarSerial(path);
        else if (!winUsb)
            device = TouchBarDisplay.Open(path, TouchBarDisplay.GenericWrite);
    }

    internal string Path { get { return path; } }

    // Sends a complete encoded frame. Unchanged frames are skipped unless force is set.
    // With partial set, only the run of columns that changed is sent.
    internal void Send(byte[] frame, bool partial, bool force)
    {
        int first = 0, lastColumn = TouchBarDisplay.Width - 1;
        if (haveLast && !force)
        {
            first = -1;
            for (int x = 0; x < TouchBarDisplay.Width && first < 0; x++)
                if (!SameColumn(frame, x)) first = x;
            if (first < 0) { LastColumns = 0; return; }
            for (int x = TouchBarDisplay.Width - 1; x > first; x--)
                if (!SameColumn(frame, x)) { lastColumn = x; break; }
            if (lastColumn < first) lastColumn = first;
        }
        if (serial != null)
        {
            if (!(partial && haveLast && !force)) { first = 0; lastColumn = TouchBarDisplay.Width - 1; }
            serial.Send(frame, first, lastColumn - first + 1);
        }
        else if (winUsb)
        {
            TouchBarWinUsb.Send(path, frame);
            first = 0;
            lastColumn = TouchBarDisplay.Width - 1;
        }
        else if (partial && haveLast && !force && (first > 0 || lastColumn < TouchBarDisplay.Width - 1))
        {
            int columns = lastColumn - first + 1;
            TouchBarDisplay.WriteHeader(region, first, columns);
            Buffer.BlockCopy(frame, TouchBarDisplay.HeaderSize + first * TouchBarDisplay.ColumnBytes, region,
                TouchBarDisplay.HeaderSize, columns * TouchBarDisplay.ColumnBytes);
            TouchBarDisplay.Control(device, TouchBarDisplay.UpdateFrame, region, TouchBarDisplay.HeaderSize + columns * TouchBarDisplay.ColumnBytes);
        }
        else
        {
            first = 0;
            lastColumn = TouchBarDisplay.Width - 1;
            TouchBarDisplay.Control(device, TouchBarDisplay.UpdateFrame, frame, TouchBarDisplay.FrameBytes);
        }
        Buffer.BlockCopy(frame, 0, last, 0, TouchBarDisplay.FrameBytes);
        haveLast = true;
        LastColumns = lastColumn - first + 1;
    }

    private bool SameColumn(byte[] frame, int x)
    {
        int o = TouchBarDisplay.HeaderSize + x * TouchBarDisplay.ColumnBytes;
        for (int i = 0; i < TouchBarDisplay.ColumnBytes; i++)
            if (frame[o + i] != last[o + i]) return false;
        return true;
    }

    internal void Clear()
    {
        haveLast = false;
        if (serial != null) serial.Clear();
        else if (winUsb) TouchBarWinUsb.Send(path, null);
        else TouchBarDisplay.Control(device, TouchBarDisplay.ClearFrame, null, 0);
    }

    public void Dispose()
    {
        if (device != null) device.Dispose();
        device = null;
        if (serial != null) serial.Dispose();
        serial = null;
    }
}

// Watches the Fn key through the driver's IOCTL_DFR_QUERY_FN_KEY, which completes when the
// Apple keyboard driver reports a change. Builds of the driver without it fail the request at once.
internal sealed class TouchBarFnWatcher : IDisposable
{
    private readonly string path;
    private readonly Action<bool> changed;
    private readonly ManualResetEvent stop = new ManualResetEvent(false);
    private readonly Thread thread;
    internal volatile bool Supported = true;
    internal volatile string Error;

    internal TouchBarFnWatcher(string path, Action<bool> changed)
    {
        this.path = path;
        this.changed = changed;
        thread = new Thread(Run) { IsBackground = true, Name = "Touch Bar Fn key" };
        thread.Start();
    }

    private void Run()
    {
        const uint Overlapped = 0x40000000;
        const int IoPending = 997, NotSupported = 50, InvalidFunction = 1, Aborted = 995;
        int failures = 0;
        IntPtr overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
        IntPtr output = Marshal.AllocHGlobal(8);
        bool safeToFree = true;
        try
        {
            using (var completed = new ManualResetEvent(false))
            using (SafeFileHandle device = TouchBarDisplay.Open(path, TouchBarDisplay.GenericRead, Overlapped))
            {
                while (!stop.WaitOne(0))
                {
                    completed.Reset();
                    var o = new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() };
                    Marshal.StructureToPtr(o, overlapped, false);
                    Marshal.WriteByte(output, 0);
                    int returned;
                    int error = 0;
                    if (!DeviceIoControl(device, TouchBarDisplay.QueryFnKey, IntPtr.Zero, 0, output, 1, out returned, overlapped))
                    {
                        error = Marshal.GetLastWin32Error();
                        if (error == IoPending)
                        {
                            safeToFree = false;
                            if (WaitHandle.WaitAny(new WaitHandle[] { completed, stop }) == 1)
                                CancelIoEx(device, overlapped);
                            error = GetOverlappedResult(device, overlapped, out returned, true) ? 0 : Marshal.GetLastWin32Error();
                            safeToFree = true;
                        }
                    }
                    if (error == 0)
                    {
                        failures = 0;
                        if (returned >= 1)
                            changed(Marshal.ReadByte(output) != 0);
                        continue;
                    }
                    if (error == Aborted && stop.WaitOne(0))
                        return;
                    if (error == NotSupported || error == InvalidFunction)
                    {
                        Supported = false;
                        Error = "This Touch Bar driver build does not report the Fn key.";
                        return;
                    }
                    if (++failures >= 5)
                    {
                        Error = new Win32Exception(error).Message;
                        return;
                    }
                    if (stop.WaitOne(2000))
                        return;
                }
            }
        }
        catch (Exception ex) { Error = ex.Message; }
        finally
        {
            // The kernel may still own the buffers if a cancelled request never completed; leak them then.
            if (safeToFree)
            {
                Marshal.FreeHGlobal(overlapped);
                Marshal.FreeHGlobal(output);
            }
        }
    }

    public void Dispose()
    {
        stop.Set();
        if (!thread.Join(2000))
            System.Diagnostics.Trace.WriteLine("Touch Bar Fn watcher did not stop in time.");
        else
            stop.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint command, IntPtr input,
        int inputLength, IntPtr output, int outputLength, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle device, IntPtr overlapped, out int transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle device, IntPtr overlapped);
}
