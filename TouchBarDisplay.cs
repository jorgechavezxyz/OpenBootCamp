using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class TouchBarDisplay
{
    internal const int Width = 2170;
    internal const int Height = 60;
    private const uint UpdateFrame = 0x8086a004;
    private const uint ClearFrame = 0x8086a008;
    private const uint PixelFormat = 0x52474241;
    private const uint BufferSmall = 0x1A;
    private static readonly Guid Interface = new Guid("2003cacd-9e7c-477c-ab06-a5a8bbb1a63e");

    internal static string Find()
    {
        return FindInterface(Interface) ?? FindInterface(TouchBarWinUsb.Interface);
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

    internal static byte[] Encode(Bitmap image)
    {
        if (image.Width != Width || image.Height != Height)
            throw new ArgumentException("Unexpected Touch Bar frame size.", "image");

        using (var stream = new MemoryStream(16 + Width * Height * 3))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)Width);
            writer.Write((ushort)Height);
            writer.Write(PixelFormat);
            writer.Write(0u);
            for (int x = 0; x < Width; x++)
                for (int y = Height - 1; y >= 0; y--)
                {
                    Color pixel = image.GetPixel(x, y);
                    writer.Write(pixel.R);
                    writer.Write(pixel.G);
                    writer.Write(pixel.B);
                }
            return stream.ToArray();
        }
    }

    internal static void Send(string path, byte[] frame)
    {
        if (path.EndsWith(TouchBarWinUsb.Interface.ToString("B"), StringComparison.OrdinalIgnoreCase)) { TouchBarWinUsb.Send(path, frame); return; }
        using (var device = CreateFile(path, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (device.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            int returned;
            if (!DeviceIoControl(device, frame == null ? ClearFrame : UpdateFrame, frame,
                frame == null ? 0 : frame.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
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
