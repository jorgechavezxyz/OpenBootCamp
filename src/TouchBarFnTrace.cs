using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

// Fn key state without a Touch Bar kernel driver.
// Apple's keyboard filter (AppleKeyboardInternalUSB.sys) tells "\DosDevices\AppleDFR" about each Fn
// press and release. With no such device (the inbox usbser setup), the send fails and the filter logs
// WPP message 28 (pressed) or 29 (released) under trace GUID TraceFile. Setup creates a real-time ETW
// session for its provider that standard users may read; this class consumes it.
internal static class TouchBarFnSession
{
    internal const string Name = "T2TouchBarFn";
    internal static readonly Guid SessionGuid = new Guid("6b1f4e3a-9c2d-4f57-8a61-2d7e0c4b9f15");
    internal static readonly Guid Provider = new Guid("ffc3ffad-1f64-451a-988f-5477944af0fd");     // AppleKeyboardInternalUSB WPP control GUID
    internal static readonly Guid TraceFile = new Guid("dee8b97d-c1e7-3ee5-e238-7072c8d7265d");    // its event-thread message GUID
    internal const ushort FnPressed = 28, FnReleased = 29;
    private const int FlushMs = 20;   // ETW delivers real-time events only when a buffer flushes
    private const string AutoLogger = @"SYSTEM\CurrentControlSet\Control\WMI\Autologger\" + Name;

    // Elevated: start the session now, keep it at every boot, and let users read it in real time.
    internal static string Install()
    {
        using (RegistryKey key = Registry.LocalMachine.CreateSubKey(AutoLogger))
        {
            key.SetValue("Guid", SessionGuid.ToString("B"));
            key.SetValue("Start", 1, RegistryValueKind.DWord);
            key.SetValue("LogFileMode", 0x110, RegistryValueKind.DWord);   // EVENT_TRACE_REAL_TIME_MODE | EVENT_TRACE_USE_MS_FLUSH_TIMER
            key.SetValue("BufferSize", 4, RegistryValueKind.DWord);
            key.SetValue("FlushTimer", FlushMs, RegistryValueKind.DWord);
            using (RegistryKey p = key.CreateSubKey(Provider.ToString("B")))
            {
                p.SetValue("Enabled", 1, RegistryValueKind.DWord);
                p.SetValue("EnableLevel", 5, RegistryValueKind.DWord);
                p.SetValue("EnableFlags", unchecked((int)0xffffffff), RegistryValueKind.DWord);
            }
        }
        // Everyone (S-1-1-0) may consume this session in real time.
        IntPtr world;
        if (!ConvertStringSidToSid("S-1-1-0", out world)) throw new Win32Exception();
        try
        {
            uint r = EventAccessControl(SessionGuid, 2 /* EventSecurityAddDACL */, world, 0x401 /* WMIGUID_QUERY | TRACELOG_ACCESS_REALTIME */, true);
            if (r != 0) throw new Win32Exception((int)r, "Allow users to read the Fn trace");
        }
        finally { LocalFree(world); }

        IntPtr props = Properties();
        try
        {
            ControlTrace(0, Name, props, 1);   // restart so the session picks up the access rules
            Marshal.FreeHGlobal(props);
            props = Properties();
            ulong handle;
            uint r = StartTrace(out handle, Name, props);
            if (r == 183) return "Fn trace session already running.";
            if (r != 0) throw new Win32Exception((int)r, "Start the Fn trace session");
            r = EnableTraceEx2(handle, Provider, 1, 5, 0xffffffff, 0, 0, IntPtr.Zero);
            if (r != 0) throw new Win32Exception((int)r, "Enable Apple keyboard tracing");
            return "Fn trace session started.";
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    internal static string Remove()
    {
        Registry.LocalMachine.DeleteSubKeyTree(AutoLogger, false);
        IntPtr props = Properties();
        try
        {
            uint r = ControlTrace(0, Name, props, 1 /* EVENT_TRACE_CONTROL_STOP */);
            return r == 0 ? "Fn trace session stopped." : "Fn trace session was not running.";
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    // EVENT_TRACE_PROPERTIES (120 bytes on x64) followed by room for the logger name.
    private static IntPtr Properties()
    {
        int size = 120 + 2 * 1024;
        IntPtr p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
        Marshal.WriteInt32(p, 0, size);
        Marshal.Copy(SessionGuid.ToByteArray(), 0, p + 24, 16);
        Marshal.WriteInt32(p, 40, 1);           // ClientContext: QPC
        Marshal.WriteInt32(p, 44, 0x20000);     // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 4);           // BufferSize (KB)
        Marshal.WriteInt32(p, 64, 0x110);       // EVENT_TRACE_REAL_TIME_MODE | EVENT_TRACE_USE_MS_FLUSH_TIMER
        Marshal.WriteInt32(p, 68, FlushMs);     // FlushTimer (ms, with USE_MS_FLUSH_TIMER)
        Marshal.WriteInt32(p, 116, 120);        // LoggerNameOffset
        return p;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint StartTrace(out ulong handle, string name, IntPtr properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint ControlTrace(ulong handle, string name, IntPtr properties, uint code);
    [DllImport("advapi32.dll")] private static extern uint EnableTraceEx2(ulong handle, [In] Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll")] private static extern uint EventAccessControl([In] Guid guid, uint operation, IntPtr sid, uint rights, bool allow);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSidToSid(string sid, out IntPtr psid);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
}

// Reads the session on a background thread and reports Fn changes.
internal sealed class TouchBarFnTrace : IDisposable
{
    private readonly Action<bool> changed;
    private readonly EventRecordCallback callback;
    private readonly IntPtr logfile;
    private ulong trace = ulong.MaxValue;
    private volatile bool disposed, ended;
    // The trace stopped by itself (not disposed): Fn presses no longer arrive.
    internal bool Ended { get { return ended; } }

    private TouchBarFnTrace(Action<bool> changed)
    {
        this.changed = changed;
        callback = OnEvent;
        logfile = Marshal.AllocHGlobal(448);   // EVENT_TRACE_LOGFILEW on x64
        for (int i = 0; i < 448; i++) Marshal.WriteByte(logfile, i, 0);
        Marshal.WriteIntPtr(logfile, 8, Marshal.StringToHGlobalUni(TouchBarFnSession.Name));
        Marshal.WriteInt32(logfile, 28, 0x100 | 0x10000000);   // PROCESS_TRACE_MODE_REAL_TIME | EVENT_RECORD
        Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
    }

    // Returns null when the session is not set up or cannot be read.
    internal static TouchBarFnTrace Open(Action<bool> changed)
    {
        var t = new TouchBarFnTrace(changed);
        t.trace = OpenTrace(t.logfile);
        if (t.trace == ulong.MaxValue)
        {
            TouchBarLog.Write("Fn trace unavailable: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            t.Free();
            return null;
        }
        var thread = new Thread(t.Run) { IsBackground = true, Name = "Touch Bar Fn trace" };
        thread.Start();
        return t;
    }

    private void Run()
    {
        ulong[] handles = { trace };
        uint r = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        if (!disposed) { ended = true; TouchBarLog.Write("Fn trace ended" + (r != 0 ? ": " + new Win32Exception((int)r).Message : ".")); }
        // ProcessTrace has returned, so no more callbacks can touch the logfile block.
        if (!disposed) CloseTrace(trace);
        disposed = true;
        GC.KeepAlive(callback);
        Free();
    }

    private void OnEvent(IntPtr record)
    {
        if (disposed) return;
        var buffer = new byte[16];
        Marshal.Copy(record + 24, buffer, 0, 16);
        if (new Guid(buffer) != TouchBarFnSession.TraceFile) return;
        ushort id = (ushort)Marshal.ReadInt16(record, 40);
        if (id == TouchBarFnSession.FnPressed) changed(true);
        else if (id == TouchBarFnSession.FnReleased) changed(false);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (trace != ulong.MaxValue) CloseTrace(trace);   // ends ProcessTrace; Run frees the logfile block after it returns
    }

    private void Free()
    {
        Marshal.FreeHGlobal(Marshal.ReadIntPtr(logfile, 8));
        Marshal.FreeHGlobal(logfile);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void EventRecordCallback(IntPtr record);
    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "OpenTraceW")] private static extern ulong OpenTrace(IntPtr logfile);
    [DllImport("advapi32.dll")] private static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] private static extern uint CloseTrace(ulong handle);
}
