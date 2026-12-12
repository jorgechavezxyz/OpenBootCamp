using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class TouchBarWinUsb
{
    internal static readonly Guid Interface = new Guid("4ec052cd-82a3-441b-b953-80c89aaf43c0");
    private const int DisplayInformationSize = 65;

    internal static void Send(string path, byte[] frame)
    {
        using (var file = CreateFile(path, 0xc0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
        {
            if (file.IsInvalid)
                Fail("Open WinUSB display");
            IntPtr usb;
            if (!WinUsb_Initialize(file, out usb))
                Fail("Initialize WinUSB display");
            try
            {
                var descriptor = new byte[9];
                if (!WinUsb_QueryInterfaceSettings(usb, 0, descriptor))
                    Fail("Read WinUSB interface descriptor");
                byte input = 0, output = 0;
                for (byte i = 0; i < descriptor[4]; i++)
                {
                    Pipe pipe;
                    if (!WinUsb_QueryPipe(usb, 0, i, out pipe))
                        Fail("Read WinUSB pipe");
                    if (pipe.Type != 2)
                        continue;
                    if ((pipe.Id & 0x80) != 0)
                        input = pipe.Id;
                    else
                        output = pipe.Id;
                }
                if (input == 0 || output == 0)
                    throw new IOException("The Touch Bar display does not expose both bulk endpoints.");

                foreach (byte id in new[] { input, output })
                {
                    uint timeout = 1800;
                    if (!WinUsb_SetPipePolicy(usb, id, 3, 4, ref timeout))
                        Fail("Set Touch Bar transfer timeout");
                }
                Write(usb, output, Command(0x47494e46), "Send GINF");
                byte[] info = Read(usb, input, DisplayInformationSize);
                if (!Response(info, 0x47494e46) || BitConverter.ToUInt32(info, 32) != TouchBarDisplay.Width
                    || BitConverter.ToUInt32(info, 36) != TouchBarDisplay.Height
                    || BitConverter.ToUInt32(info, 53) != 0x52474241)
                    throw new IOException("The Touch Bar reported a " + BitConverter.ToUInt32(info, 32) + " x " + BitConverter.ToUInt32(info, 36)
                        + " display; openbootcamp expected " + TouchBarDisplay.Width + " x " + TouchBarDisplay.Height + " for this Mac.");

                Write(usb, output, Command(0x52454459), "Send REDY");
                if (frame == null)
                {
                    Write(usb, output, Command(0x434c5244), "Send CLRD");
                    return;
                }
                ulong idStamp = (ulong)DateTime.UtcNow.Ticks;
                Write(usb, output, BuildFrame(frame, idStamp), "Send framebuffer");
                byte[] ack = Read(usb, input, 40);
                if (!Response(ack, 0x5544434c) || BitConverter.ToUInt64(ack, 32) != idStamp)
                    throw new IOException("Touch Bar did not acknowledge the submitted frame.");
            }
            finally { WinUsb_Free(usb); }
        }
    }

    // Wire layout follows the MIT-licensed DfrProtocol.c in the bundled upstream driver.
    internal static byte[] BuildFrame(byte[] frame, ulong id)
    {
        int count = TouchBarDisplay.Width * TouchBarDisplay.Height * 3;
        if (frame.Length != count + 16)
            throw new ArgumentException("Unexpected framebuffer length.");
        var packet = new byte[(60 + count + 80 + 15) & ~15];
        Put(packet, 0, 0x00120002);
        Put(packet, 4, 9);
        Put(packet, 12, (uint)packet.Length - 16);
        packet[16] = 1;
        packet[18] = (byte)id;
        Buffer.BlockCopy(frame, 0, packet, 48, 8);
        Put(packet, 56, (uint)count);
        Buffer.BlockCopy(frame, 16, packet, 60, count);
        int footer = 60 + count;
        Put(packet, footer + 12, 0xfffe);
        Put(packet, footer + 28, 0x00080001);
        BitConverter.GetBytes(id).CopyTo(packet, footer + 32);
        Put(packet, footer + 52, 0x00080002);
        Put(packet, footer + 76, 0xffff);
        return packet;
    }

    private static byte[] Command(uint key)
    {
        var data = new byte[32];
        Put(data, 0, 0x15120002);
        Put(data, 12, 16);
        Put(data, 16, key);
        Put(data, 28, 16);
        return data;
    }

    private static void Put(byte[] buffer, int offset, uint value) { BitConverter.GetBytes(value).CopyTo(buffer, offset); }

    private static bool Response(byte[] bytes, uint expected)
    {
        uint header = BitConverter.ToUInt32(bytes, 0);
        return (header == 0x01140000 || header == 0x01120002) && BitConverter.ToUInt32(bytes, 16) == expected;
    }

    private static byte[] Read(IntPtr usb, byte pipe, int size)
    {
        var buffer = new byte[size];
        uint actual;
        if (!WinUsb_ReadPipe(usb, pipe, buffer, (uint)size, out actual, IntPtr.Zero))
            Fail("Read Touch Bar display response");
        if (actual != size)
            throw new IOException("The Touch Bar response had an unexpected length.");
        return buffer;
    }

    private static void Write(IntPtr usb, byte pipe, byte[] buffer, string phase)
    {
        uint actual;
        if (!WinUsb_WritePipe(usb, pipe, buffer, (uint)buffer.Length, out actual, IntPtr.Zero))
            Fail(phase);
        if (actual != buffer.Length)
            throw new IOException("The Touch Bar accepted only part of the display request.");
    }

    private static void Fail(string phase)
    {
        int error = Marshal.GetLastWin32Error();
        throw new Win32Exception(error, phase + ": " + new Win32Exception(error).Message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pipe { internal int Type; internal byte Id; internal ushort PacketSize; internal byte Interval; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Initialize(SafeFileHandle file, out IntPtr usb);
    [DllImport("winusb.dll")] private static extern bool WinUsb_Free(IntPtr usb);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryInterfaceSettings(IntPtr usb, byte setting, [Out] byte[] descriptor);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryPipe(IntPtr usb, byte setting, byte index, out Pipe pipe);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte id, uint policy, uint length, ref uint value);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_ReadPipe(IntPtr usb, byte pipe, [Out] byte[] bytes, uint length, out uint actual, IntPtr overlapped);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_WritePipe(IntPtr usb, byte pipe, byte[] bytes, uint length, out uint actual, IntPtr overlapped);
}
