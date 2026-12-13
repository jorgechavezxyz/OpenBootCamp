using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// The keyboard backlight of a T2 Mac, through Apple's keyboard filter driver (Boot Camp's
// AppleKeyboardInternalUSB.sys, the path Apple's Boot Camp tray app uses). The driver passes the
// keyboard's own backlight reports on, the same ones Linux's hid-apple sends: 0xBF reads the range
// {version 1, off, min, max}, 0xB0 sets {version 1, level, fade}.
//
// Behaves like macOS:
// - The user picks a level (0..1, kept per user): what the Touch Bar slider and the app show.
// - With automatic brightness on, the light sensor scales it: full in a dim room, fading out in
//   bright light. Readings are smoothed and small changes ignored, so it never flickers.
// - It fades out after a minute without keyboard or mouse input and comes back on the next touch.
// - Changes fade instead of jumping.
internal static class KeyboardBacklight
{
    private const string Device = @"\\.\AppleKeyboardInternalUSB";
    private const uint GetConfig = 0xB403204C;
    private const uint SetLevel = 0xB4032050;
    private const string KeyPath = @"Software\openbootcamp";
    private const int IdleOffMs = 60000;          // fade out after a minute without input
    private const int FadeChange = 400, FadeIdle = 1500;   // the keyboard's fade time units (ms)

    private static readonly object gate = new object();
    private static int min = -1, max = -1, lastWritten = -1, lastWriteTick;
    // Rewrite the level this often even when nothing changed: the keyboard can reset itself (sleep,
    // USB reset, Apple's driver restarting) without telling us, and a same-level write is invisible.
    private const int RefreshMs = 30000;
    private static double logLux = double.NaN;    // smoothed, log10
    private static double ambient = 1;            // 0..1 scale from the room's light
    private static Thread worker;
    private static readonly AutoResetEvent poke = new AutoResetEvent(false);
    private static object sensor;                 // Windows.Devices.Sensors.LightSensor
    private static int sensorFailures;
    private static DateTime nextSensorTry = DateTime.MinValue;

    // ── Settings ──

    internal static bool Available { get { lock (gate) return ReadRange(); } }

    internal static float Level
    {
        get
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                    return k == null ? 0.5f : Clamp(Convert.ToSingle(k.GetValue("KeyboardBrightness", "0.5"), CultureInfo.InvariantCulture));
            }
            catch (Exception) { return 0.5f; }
        }
    }

    internal static bool Automatic
    {
        get
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath)) return k == null || !0.Equals(k.GetValue("KeyboardAutoBrightness")); }
            catch (Exception) { return true; }
        }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue("KeyboardAutoBrightness", value ? 1 : 0, RegistryValueKind.DWord);
            lock (gate) { if (!value) ambient = 1; logLux = double.NaN; }
            poke.Set();
        }
    }

    internal static event Action Changed;

    private static volatile bool lidClosed;
    internal static bool LidClosed { get { return lidClosed; } set { if (lidClosed == value) return; lidClosed = value; poke.Set(); } }

    // After sleep the keyboard comes back at its own default level while lastWritten still holds
    // ours, so nothing would be written. Forget it and apply again now and while the keyboard
    // re-enumerates (it can take several seconds after wake).
    internal static void Resumed()
    {
        var timers = new System.Collections.Generic.List<System.Threading.Timer>();
        foreach (int delay in new[] { 0, 2000, 6000, 15000 })
            timers.Add(new System.Threading.Timer(_ => { lock (gate) { lastWritten = -1; } poke.Set(); }, null, delay, System.Threading.Timeout.Infinite));
        resumeTimers = timers;   // keep them alive until they fire
    }
    private static System.Collections.Generic.List<System.Threading.Timer> resumeTimers;

    internal static void Set(float level)
    {
        level = Clamp(level);
        try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue("KeyboardBrightness", level.ToString("0.###", CultureInfo.InvariantCulture)); }
        catch (Exception) { }
        Apply(true, 0);   // the finger decides: no fade, no hysteresis
        Action c = Changed;
        if (c != null) try { c(); } catch (Exception) { }
    }

    internal static void Step(float delta) { Set(Level + delta); }

    // Sign-in and wake: the keyboard may have reset itself; write the level again and keep
    // following the light and idle time. Only in a signed-in session (it needs the user's input).
    internal static void Start()
    {
        lock (gate)
        {
            lastWritten = -1;
            logLux = double.NaN;
            if (worker == null && System.Diagnostics.Process.GetCurrentProcess().SessionId != 0)
            {
                worker = new Thread(Run) { IsBackground = true, Name = "Keyboard backlight", Priority = ThreadPriority.BelowNormal };
                worker.Start();
            }
        }
        poke.Set();
    }

    // ── Worker ──

    private static void Run()
    {
        bool wasIdle = false;
        while (true)
        {
            try
            {
                if (!Available) { poke.WaitOne(60000); continue; }   // no Apple keyboard driver (yet)
                bool idle = IdleMs() >= IdleOffMs;
                if (Automatic) Sample();
                Apply(false, idle != wasIdle ? (idle ? FadeIdle : 0) : FadeChange, idle);
                wasIdle = idle;
                // Idle: check input often, so the light is back the moment a key is touched.
                poke.WaitOne(idle ? 200 : 1000);
            }
            catch (Exception ex)
            {
                TouchBarLog.Write("Keyboard backlight: " + ex.Message);
                Thread.Sleep(5000);
            }
        }
    }

    private static void Apply(bool force, int fade, bool idle = false)
    {
        lock (gate)
        {
            if (!ReadRange()) return;
            if (!force) idle = idle || IdleMs() >= IdleOffMs;
            double level = Level;
            if (Automatic) level *= ambient;
            if (idle || lidClosed) level = 0;
            int value = level < 0.02 ? 0 : min + (int)Math.Round(level * (max - min));
            bool stale = Environment.TickCount - lastWriteTick > RefreshMs;
            if (value == lastWritten && !stale) return;
            // Ignore tiny light changes (a few percent): only a real change in the room moves it.
            if (!force && !stale && lastWritten > 0 && value > 0 && Math.Abs(value - lastWritten) < (max - min) * 0.04) return;
            if (stale && lastWritten > 0 && value > 0 && Math.Abs(value - lastWritten) < (max - min) * 0.04) value = lastWritten;   // refresh: same level
            byte[] input = { 1, (byte)value, (byte)(value >> 8), (byte)fade, (byte)(fade >> 8) };
            if (Io(SetLevel, input, null)) { lastWritten = value; lastWriteTick = Environment.TickCount; }
            else { lastWritten = -1; max = -1; }   // keyboard gone (sleep, driver restart): look again
        }
    }

    // ── Light sensor ──

    private static void Sample()
    {
        double lux = ReadLux();
        if (lux < 0) return;   // no reading: keep the last scale
        double l = Math.Log10(Math.Max(lux, 0.1));
        lock (gate)
        {
            // Follow quickly into darkness (as macOS lights the keys when the room goes dark) and
            // more slowly into brightness, so a passing reflection doesn't switch them off.
            if (double.IsNaN(logLux)) logLux = l;
            else logLux += (l - logLux) * (l < logLux ? 0.5 : 0.25);
            ambient = Factor(Math.Pow(10, logLux));
        }
    }

    // Full up to 20 lux (a dim room), off from 400 lux (bright indoor light, daylight), a log-scale
    // fade between: the eye sees light logarithmically.
    internal static double Factor(double lux)
    {
        const double Dark = 20, Bright = 400;
        if (lux <= Dark) return 1;
        if (lux >= Bright) return 0;
        return 1 - Math.Log(lux / Dark) / Math.Log(Bright / Dark);
    }

    private static double ReadLux()
    {
        try
        {
            if (sensor == null)
            {
                if (DateTime.UtcNow < nextSensorTry) return -1;
                sensor = Windows.Devices.Sensors.LightSensor.GetDefault();
                if (sensor == null) { nextSensorTry = DateTime.UtcNow.AddMinutes(5); return -1; }   // none (yet)
            }
            Windows.Devices.Sensors.LightSensorReading r = ((Windows.Devices.Sensors.LightSensor)sensor).GetCurrentReading();
            if (r == null) throw new InvalidOperationException("no reading");
            sensorFailures = 0;
            return r.IlluminanceInLux;
        }
        catch (Exception)
        {
            // The sensor can disappear over sleep: after a few failures, open it again.
            if (++sensorFailures >= 3) { sensor = null; sensorFailures = 0; nextSensorTry = DateTime.UtcNow.AddSeconds(30); }
            return -1;
        }
    }

    // ── Plumbing ──

    private static uint IdleMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.dwTime);
    }

    private static bool ReadRange()
    {
        if (max > 0) return true;
        var output = new byte[7];
        if (!Io(GetConfig, null, output) || output[0] != 1) return false;
        int on = output[3] | output[4] << 8, top = output[5] | output[6] << 8;
        if (top <= 0 || on < 0 || on >= top) return false;
        min = on;
        max = top;
        return true;
    }

    private static float Clamp(float v) { return float.IsNaN(v) ? 0.5f : v < 0 ? 0 : v > 1 ? 1 : v; }

    private static bool Io(uint code, byte[] input, byte[] output)
    {
        using (SafeFileHandle h = CreateFile(Device, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (h.IsInvalid) return false;
            uint returned;
            return DeviceIoControl(h, code, input, input == null ? 0u : (uint)input.Length, output, output == null ? 0u : (uint)output.Length, out returned, IntPtr.Zero)
                && (output == null || returned >= output.Length);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
