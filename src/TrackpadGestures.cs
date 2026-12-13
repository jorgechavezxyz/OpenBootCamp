using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

// macOS trackpad behaviour on top of Apple's Precision Trackpad driver, from user mode (no driver):
// - Two-finger click is a secondary (right) click, held while the fingers stay down, so a
//   two-finger click-and-drag is a right-button drag (games rotate the camera with it).
//   Windows itself turns a two-finger press into a left click.
// - Force click: pressing harder after the click sends a middle click (open link in new tab,
//   close tab), like macOS's force click does a lookup/preview.
// Touch data comes from the touchpad's raw input (Apple's report: 5 contacts of
// {id, 0, x, y, pressure, flags}, then scan time, contact count, button). A low-level mouse hook
// swaps the left button for the right one. Both run on their own thread so a busy UI can't slow
// the pointer down.
internal static class TrackpadGestures
{
    private const string KeyPath = @"Software\openbootcamp";
    private const int ForceOn = 650, ForceOff = 350;   // pressure: light touch ~20, click 100-200
    private static Thread thread;
    private static volatile int contacts, pressure, lastReport;
    private static bool converting, forced;
    private static IntPtr hook;
    private static HookProc hookProc;
    private static WndProc windowProc;

    internal static bool SecondaryClick { get { return Read("TwoFingerSecondaryClick"); } set { Write("TwoFingerSecondaryClick", value); } }
    internal static bool ForceClick { get { return Read("ForceClick"); } set { Write("ForceClick", value); } }

    internal static void Start()
    {
        if (thread != null || System.Diagnostics.Process.GetCurrentProcess().SessionId == 0) return;
        thread = new Thread(Run) { IsBackground = true, Name = "Trackpad gestures", Priority = ThreadPriority.Highest };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void Run()
    {
        try
        {
            windowProc = WindowProc;
            var wc = new WNDCLASS { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(windowProc), lpszClassName = "openbootcamp.TrackpadGestures", hInstance = GetModuleHandle(null) };
            RegisterClass(ref wc);
            IntPtr window = CreateWindowEx(0, wc.lpszClassName, "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            var device = new[] { new RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x05, dwFlags = 0x100, hwndTarget = window } };
            if (!RegisterRawInputDevices(device, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            { TouchBarLog.Write("Trackpad gestures: no touchpad input (" + Marshal.GetLastWin32Error() + ")"); return; }
            hookProc = MouseHook;
            hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        }
        catch (Exception ex) { TouchBarLog.Write("Trackpad gestures: " + ex.Message); }
    }

    private static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == 0xFF) { try { OnRawInput(l); } catch (Exception) { } }
        return DefWindowProc(h, msg, w, l);
    }

    private static readonly byte[] buffer = new byte[512];
    private static void OnRawInput(IntPtr handle)
    {
        uint header = (uint)(IntPtr.Size == 8 ? 24 : 16), size = (uint)buffer.Length;
        if (GetRawInputData(handle, 0x10000003, buffer, ref size, header) == unchecked((uint)-1)) return;
        int off = (int)header;
        int each = BitConverter.ToInt32(buffer, off), count = BitConverter.ToInt32(buffer, off + 4);
        if (each != 50 || count < 1 || buffer[off + 8] != 5) return;   // not Apple's report layout
        int r = off + 8 + each * (count - 1);   // the latest report
        int n = buffer[r + 48];
        int max = 0;
        for (int i = 0; i < Math.Min(n, 5); i++)
        {
            int c = r + 1 + i * 9;
            if ((buffer[c + 8] & 1) == 0) continue;   // finger lifted
            max = Math.Max(max, buffer[c + 6] | buffer[c + 7] << 8);
        }
        contacts = n;
        pressure = max;
        lastReport = Environment.TickCount;
        bool button = buffer[r + 49] != 0;
        // Force click: once per press, after the click, when pushed clearly harder.
        if (!button) forced = false;
        else if (!forced && max >= ForceOn && !converting && ForceClick) { forced = true; Click(0x20, 0x40); }
        else if (forced && max < ForceOff) forced = false;
    }

    private static IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            int msg = w.ToInt32();
            bool injected = (Marshal.ReadInt32(l, 12) & 1) != 0;
            if (!injected && msg == 0x201 && contacts >= 2 && Environment.TickCount - lastReport < 250 && SecondaryClick)
            {
                converting = true;
                Click(0x08, 0);   // right down
                return new IntPtr(1);
            }
            if (!injected && msg == 0x202 && converting)
            {
                converting = false;
                Click(0x10, 0);   // right up
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, code, w, l);
    }

    private static void Click(uint down, uint up)
    {
        var inputs = new INPUT[up == 0 ? 1 : 2];
        inputs[0].type = 0; inputs[0].mi.dwFlags = down;
        if (up != 0) { inputs[1].type = 0; inputs[1].mi.dwFlags = up; }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    private static bool Read(string name)
    {
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath)) return k == null || !0.Equals(k.GetValue(name)); }
        catch (Exception) { return true; }
    }

    private static void Write(string name, bool value)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
    }

    // ── Win32 ──
    private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    private delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS { public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
}
