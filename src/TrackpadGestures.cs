using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

// macOS trackpad behaviour on top of Apple's Precision Trackpad driver, from user mode (no driver):
// - Two-finger click is a secondary (right) click, held while the fingers stay down. (Moving
//   two fingers still scrolls, as Windows decides: it is not a right-button drag for games.)
//   Windows itself turns a two-finger press into a left click.
// - Force click: pressing harder after the click plays a firm haptic click on the trackpad and
//   runs the chosen action (middle click by default: open link in new tab, close tab).
// Touch data comes from the touchpad's raw input (Apple's report: 5 contacts of
// {id, 0, x, y, pressure, flags}, then scan time, contact count, button). A low-level mouse hook
// swaps the left button for the right one. Both run on their own thread so a busy UI can't slow
// the pointer down.
internal static class TrackpadGestures
{
    private const string KeyPath = @"Software\openbootcamp";
    // Force click, as on macOS: a second stage at about twice the force of the first click
    // (Apple: ~35-75 g to click, ~100-150 g for the deeper click), measured from this press's own
    // click so a light or heavy hand both work. Raw pressure: light touch ~20, click 100-200.
    // Medium is 2x with a floor of 260 (never below: resting fingers don't trigger it).
    private static int clickPressure, releasedAt;
    private static Thread thread;
    private static volatile int contacts, pressure, lastReport;
    private static bool forced;
    // Set on the hook thread, read and cleared on the trackpad thread too: 1 while a two-finger
    // press is being sent as the right button. Cleared with an exchange so only one thread sends
    // the matching right-button release.
    private static int convertingFlag;
    private static bool converting { get { return Volatile.Read(ref convertingFlag) != 0; } }
    private static IntPtr hook;
    private static HookProc hookProc;
    private static WndProc windowProc;

    // Settings, cached: the mouse hook runs for every click and must not touch the registry.
    internal static readonly string[] Actions = { "Middle click", "Right click", "Back", "Forward", "Copy", "Nothing (feel only)" };
    internal static readonly string[] Pressures = { "Light", "Medium", "Firm" };
    private static readonly double[] Ratios = { 1.6, 2.0, 2.5 };
    private static readonly int[] Floors = { 200, 260, 340 };
    private static volatile bool enabled = ReadBool("TrackpadImprovements", true), secondary = ReadBool("TwoFingerSecondaryClick", true),
        force = ReadBool("ForceClick", true), haptic = ReadBool("ForceClickHaptic", true);
    private static volatile bool forceVerified;
    private static volatile int forcePressure = ReadInt("ForceClickPressure", 1, 2), forceAction = ReadInt("ForceClickAction", 0, 5);

    internal static bool Enabled { get { return enabled; } set { enabled = value; Write("TrackpadImprovements", value ? 1 : 0); if (!value) ReleaseRight(); } }
    internal static bool SecondaryClick { get { return secondary; } set { secondary = value; Write("TwoFingerSecondaryClick", value ? 1 : 0); } }
    internal static bool ForceClick { get { return force; } set { force = value; Write("ForceClick", value ? 1 : 0); } }
    internal static bool ForceHaptic { get { return haptic; } set { haptic = value; Write("ForceClickHaptic", value ? 1 : 0); } }
    internal static int ForcePressure { get { return forcePressure; } set { forcePressure = Math.Max(0, Math.Min(2, value)); Write("ForceClickPressure", forcePressure); } }
    internal static int ForceAction { get { return forceAction; } set { forceAction = Math.Max(0, Math.Min(Actions.Length - 1, value)); Write("ForceClickAction", forceAction); } }

    // Trackpads whose pressure report and haptic actuator we have verified. Force click and haptics
    // are offered only on these; two-finger right click works on any Precision Touchpad.
    // 05AC:0277 = MacBook Pro 13" 2018-2019 (A1989/A2159).
    private static readonly int[] ForceTouchVerified = { 0x0277 };

    // A Windows Precision Touchpad is present (two-finger right click can work).
    internal static bool TouchpadPresent { get { return Touchpads().Count > 0; } }

    // A trackpad on the verified list is present (force click and haptics).
    internal static bool ForceTouchSupported
    {
        get { foreach (int[] t in Touchpads()) if (t[0] == 0x05AC && Array.IndexOf(ForceTouchVerified, t[1]) >= 0) return true; return false; }
    }

    // Vendor and product id of every raw-input Precision Touchpad (usage page 0x0D, usage 0x05).
    private static System.Collections.Generic.List<int[]> Touchpads()
    {
        var found = new System.Collections.Generic.List<int[]>();
        try
        {
            uint count = 0, entry = (uint)(IntPtr.Size * 2);
            if (GetRawInputDeviceList(null, ref count, entry) != 0 || count == 0) return found;
            var list = new byte[count * entry];
            int got = (int)GetRawInputDeviceList(list, ref count, entry);
            for (int i = 0; i < got; i++)
            {
                IntPtr dev = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(list, (int)(i * entry))) : new IntPtr(BitConverter.ToInt32(list, (int)(i * entry)));
                var info = new byte[32];
                BitConverter.GetBytes(32).CopyTo(info, 0);
                uint size = 32;
                if (GetRawInputDeviceInfo(dev, 0x2000000b, info, ref size) == unchecked((uint)-1)) continue;
                if (BitConverter.ToInt32(info, 4) != 2) continue;   // RIM_TYPEHID
                if (BitConverter.ToUInt16(info, 20) == 0x0D && BitConverter.ToUInt16(info, 22) == 0x05)
                    found.Add(new[] { BitConverter.ToInt32(info, 8), BitConverter.ToInt32(info, 12) });
            }
        }
        catch (Exception) { }
        return found;
    }

    internal static void Start()
    {
        if (thread != null || System.Diagnostics.Process.GetCurrentProcess().SessionId == 0) return;
        forceVerified = ForceTouchSupported;
        thread = new Thread(Run) { IsBackground = true, Name = "Trackpad gestures", Priority = ThreadPriority.Highest };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // The mouse hook gets a thread of its own. Windows calls a low-level hook through the
        // installing thread's message queue for every pointer move; sharing that queue with the
        // trackpad's raw input (100+ reports a second) made each move wait behind touch reports,
        // which delayed every move.
        hookThread = new Thread(RunHook) { IsBackground = true, Name = "Trackpad mouse hook", Priority = ThreadPriority.Highest };
        hookThread.Start();
    }

    private static Thread hookThread;

    private static void RunHook()
    {
        try
        {
            hookProc = MouseHook;
            hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) { TouchBarLog.Write("Trackpad gestures: no mouse hook (" + Marshal.GetLastWin32Error() + ")"); return; }
            // Every minute: put the hook back (Windows silently drops a low-level hook that was too
            // slow under heavy load, which would end two-finger right click). A hook belongs to the
            // thread that set it, so this runs here.
            SetTimer(IntPtr.Zero, UIntPtr.Zero, 60000, IntPtr.Zero);
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == 0x113 && msg.hwnd == IntPtr.Zero) { try { Rehook(); } catch (Exception) { } continue; }
                TranslateMessage(ref msg); DispatchMessage(ref msg);
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Trackpad mouse hook: " + ex.Message); }
    }

    private static void Rehook()
    {
        if (converting) return;   // never swap hooks in the middle of a converted right click
        IntPtr fresh = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
        if (fresh != IntPtr.Zero) { IntPtr old = hook; hook = fresh; if (old != IntPtr.Zero) UnhookWindowsHookEx(old); }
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
            // Every minute: look for a verified trackpad again if none was found (it can appear
            // after sign-in or wake).
            SetTimer(window, new UIntPtr(1), 60000, IntPtr.Zero);
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        }
        catch (Exception ex) { TouchBarLog.Write("Trackpad gestures: " + ex.Message); }
    }

    private static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == 0xFF) { try { OnRawInput(l); } catch (Exception) { } }
        else if (msg == 0x113) { try { Maintain(); } catch (Exception ex) { TouchBarLog.Write("Trackpad gestures: " + ex.Message); } }
        return DefWindowProc(h, msg, w, l);
    }

    private static readonly byte[] buffer = new byte[8192];
    private static void OnRawInput(IntPtr handle)
    {
        uint header = (uint)(IntPtr.Size == 8 ? 24 : 16), size = (uint)buffer.Length;
        if (GetRawInputData(handle, 0x10000003, buffer, ref size, header) == unchecked((uint)-1)) return;
        int off = (int)header;
        int each = BitConverter.ToInt32(buffer, off), count = BitConverter.ToInt32(buffer, off + 4);
        if (each < 1 || count < 1 || off + 8 + each * count > size) return;
        if (each != 50) { OnGenericReports(handle, off, each, count); return; }   // not Apple's report layout
        // A busy system delivers several reports at once: handle each, so no press or release is missed.
        for (int i = 0; i < count; i++)
            if (buffer[off + 8 + each * i] == 5) OnReport(off + 8 + each * i);
    }

    private static void Maintain()
    {
        if (!forceVerified) forceVerified = ForceTouchSupported;
    }

    // Any other Precision Touchpad: read just the contact count through its HID descriptor, which
    // is all two-finger right click needs.
    private static IntPtr preparsedFor;
    private static byte[] preparsed;
    private static void OnGenericReports(IntPtr handle, int off, int each, int count)
    {
        IntPtr device = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(buffer, 8)) : new IntPtr(BitConverter.ToInt32(buffer, 8));
        if (device != preparsedFor || preparsed == null)
        {
            uint size = 0;
            GetRawInputDeviceInfo(device, 0x20000005, null, ref size);
            if (size == 0 || size > 1 << 20) return;
            var data = new byte[size];
            if (GetRawInputDeviceInfo(device, 0x20000005, data, ref size) == unchecked((uint)-1)) return;
            preparsed = data; preparsedFor = device;
        }
        var report = new byte[each];
        for (int i = 0; i < count; i++)
        {
            Buffer.BlockCopy(buffer, off + 8 + each * i, report, 0, each);
            uint value;
            if (HidP_GetUsageValue(0, 0x0D, 0, 0x54, out value, preparsed, report, (uint)each) != 0x00110000) continue;
            // In hybrid mode only a frame's first report carries the count; the rest say 0.
            if (value == 0) continue;
            contacts = (int)value;
            lastReport = Environment.TickCount;
        }
    }

    private static void OnReport(int r)
    {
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
        // A right button held for a two-finger click whose left-button release never reached the hook
        // (the hook timed out under load): let go shortly after the trackpad says it's released.
        if (button) releasedAt = 0;
        else if (converting)
        {
            if (releasedAt == 0) releasedAt = Environment.TickCount;
            else if (Environment.TickCount - releasedAt > 300) ReleaseRight();
        }
        // Force click: once per press, after the click, when pushed clearly harder.
        if (!button) { forced = false; clickPressure = 0; return; }
        if (clickPressure == 0) clickPressure = Math.Max(max, 60);   // the force the first click took
        int level = forcePressure;
        int threshold = Math.Max(Floors[level], (int)(clickPressure * Ratios[level]));
        if (!forced && max >= threshold && !converting && enabled && force && forceVerified) { forced = true; ForceClicked(); }
        else if (forced && max < threshold * 0.6) forced = false;   // ease off to arm it again
    }

    private static IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        // Pointer moves (by far the most calls) pass straight through.
        if (code >= 0 && w.ToInt32() != 0x200)
        {
            int msg = w.ToInt32();
            bool injected = (Marshal.ReadInt32(l, 12) & 1) != 0;
            if (!injected && msg == 0x201 && contacts >= 2 && Environment.TickCount - lastReport < 250 && enabled && secondary)
            {
                Volatile.Write(ref convertingFlag, 1);
                Click(0x08, 0);   // right down
                return new IntPtr(1);
            }
            if (!injected && msg == 0x202 && converting)
            {
                if (Interlocked.Exchange(ref convertingFlag, 0) != 0) Click(0x10, 0);   // right up
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, code, w, l);
    }

    private static void ReleaseRight()
    {
        if (Interlocked.Exchange(ref convertingFlag, 0) != 0) Click(0x10, 0);
    }

    private static void ForceClicked()
    {
        if (haptic) Pulse(Strong);
        switch (forceAction)
        {
            case 0: Click(0x20, 0x40); break;                    // middle
            case 1: Click(0x08, 0x10); break;                    // right
            case 2: XButton(1); break;                           // back
            case 3: XButton(2); break;                           // forward
            case 4: Keys(0x11, 0x43); break;                     // Ctrl+C
        }
    }

    private static void XButton(uint which)
    {
        var inputs = new INPUT[2];
        inputs[0].mi.dwFlags = 0x80; inputs[0].mi.mouseData = which;
        inputs[1].mi.dwFlags = 0x100; inputs[1].mi.mouseData = which;
        SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    private static void Keys(ushort modifier, ushort key)
    {
        var inputs = new KEYINPUTS[4];
        ushort[] vk = { modifier, key, key, modifier };
        for (int i = 0; i < 4; i++) { inputs[i].type = 1; inputs[i].ki.wVk = vk[i]; inputs[i].ki.dwFlags = i >= 2 ? 2u : 0u; }
        SendInput(4, inputs, Marshal.SizeOf(typeof(KEYINPUTS)));
    }

    private static void Click(uint down, uint up)
    {
        var inputs = new INPUT[up == 0 ? 1 : 2];
        inputs[0].type = 0; inputs[0].mi.dwFlags = down;
        if (up != 0) { inputs[1].type = 0; inputs[1].mi.dwFlags = up; }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    // ── Haptics ──
    // The trackpad's actuator is its own HID interface (MI_03, vendor page 0xFF00 usage 0x0D),
    // driven with output report 0x53 {0x53, 0x01, actuation id}. Ids 1-6 are light to medium
    // ticks, 0x0F and 0x10 a firm click: what macOS plays for the deeper force click.
    private const byte Strong = 0x0F;
    private static Microsoft.Win32.SafeHandles.SafeFileHandle actuator;

    private static readonly object actuatorGate = new object();

    // Off the input thread: a USB write must never delay the pointer.
    internal static void Pulse(byte id)
    {
        ThreadPool.QueueUserWorkItem(delegate { lock (actuatorGate) PulseNow(id); });
    }

    private static void PulseNow(byte id)
    {
        try
        {
            if (actuator == null || actuator.IsInvalid)
            {
                string path = FindActuator();
                if (path == null) return;
                actuator = CreateFile(path, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (actuator.IsInvalid) return;
            }
            var report = new byte[64];
            report[0] = 0x53; report[1] = 0x01; report[2] = id;
            int written;
            if (!WriteFile(actuator, report, report.Length, out written, IntPtr.Zero)) { actuator.Dispose(); actuator = null; }
        }
        catch (Exception) { actuator = null; }
    }

    private static string FindActuator()
    {
        Guid hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        uint length;
        if (CM_Get_Device_Interface_List_Size(out length, ref hid, null, 0) != 0 || length < 2) return null;
        var list = new char[length];
        if (CM_Get_Device_Interface_List(ref hid, null, list, length, 0) != 0) return null;
        foreach (string path in new string(list).Split('\0'))
            foreach (int pid in ForceTouchVerified)
                if (path.IndexOf("vid_05ac&pid_" + pid.ToString("x4") + "&mi_03", StringComparison.OrdinalIgnoreCase) >= 0)
                    return path;
        return null;
    }

    private static bool ReadBool(string name, bool fallback) { return ReadInt(name, fallback ? 1 : 0, 1) != 0; }

    private static int ReadInt(string name, int fallback, int max)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                object v = k == null ? null : k.GetValue(name);
                return v is int ? Math.Max(0, Math.Min(max, (int)v)) : fallback;
            }
        }
        catch (Exception) { return fallback; }
    }

    private static void Write(string name, int value)
    {
        try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue(name, value, RegistryValueKind.DWord); }
        catch (Exception) { }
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
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct KEYINPUTS { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList(byte[] list, ref uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, byte[] data, ref uint size);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int type, ushort page, ushort collection, ushort usage, out uint value, byte[] preparsed, byte[] report, uint length);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, KEYINPUTS[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] b, int length, out int written, IntPtr overlapped);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List_Size(out uint length, ref Guid cls, string device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List(ref Guid cls, string device, char[] buffer, uint length, uint flags);
}
