using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// The keyboard backlight of a T2 Mac, through Apple's keyboard filter driver (Boot Camp's
// AppleKeyboardInternalUSB.sys, the same path Apple's Boot Camp tray app uses). The driver passes
// the keyboard's own backlight reports on: 0xBF reads the range, 0xB0 sets a level.
//
// The user picks a level (0..1, kept per user). With automatic brightness on, the light sensor
// scales it: full in a dark room, fading out in bright light, the way macOS does it.
internal static class KeyboardBacklight
{
    private const string Device = @"\\.\AppleKeyboardInternalUSB";
    private const uint GetConfig = 0xB403204C;   // {version 1, u16 off, u16 min, u16 max}
    private const uint SetLevel = 0xB4032050;    // {version 1, u16 level, u16 fade}
    private const string KeyPath = @"Software\openbootcamp";

    private static readonly object gate = new object();
    private static int min = -1, max = -1, lastWritten = -1;
    private static double ambientFactor = 1;
    private static Timer sensorTimer;
    private static object sensor;   // Windows.Devices.Sensors.LightSensor, loaded only when used
    private static double smoothedLux = -1;

    internal static bool Available
    {
        get { lock (gate) return ReadRange(); }
    }

    // The level the user chose, 0..1 (what the Touch Bar slider shows).
    internal static float Level
    {
        get
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath)) return k == null ? 0.5f : Clamp(Convert.ToSingle(k.GetValue("KeyboardBrightness", "0.5"), System.Globalization.CultureInfo.InvariantCulture)); }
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
            if (value) StartAutomatic(); else { StopAutomatic(); Apply(0); }
        }
    }

    internal static void Set(float level)
    {
        level = Clamp(level);
        try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue("KeyboardBrightness", level.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)); }
        catch (Exception) { }
        Apply(0);
    }

    internal static void Step(float delta) { Set(Level + delta); }

    // Starts the backlight at the saved level (sign-in, wake) and, if on, the light sensor.
    internal static void Restore()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            lock (gate) lastWritten = -1;   // the keyboard may have reset itself: write again
            Apply(0);
            if (Automatic) StartAutomatic();
        });
    }

    // Writes the user's level, scaled by the room's light when automatic.
    private static void Apply(int fade)
    {
        lock (gate)
        {
            if (!ReadRange()) return;
            float level = Level;
            if (Automatic) level *= (float)ambientFactor;
            int value = level < 0.01f ? 0 : min + (int)Math.Round(level * (max - min));
            if (value == lastWritten) return;
            byte[] input = { 1, (byte)value, (byte)(value >> 8), (byte)fade, (byte)(fade >> 8) };
            if (Io(SetLevel, input, null)) lastWritten = value;
        }
    }

    private static bool ReadRange()
    {
        if (max > 0) return true;
        var output = new byte[7];
        if (!Io(GetConfig, null, output) || output[0] != 1) return false;
        int on = output[3] | output[4] << 8, top = output[5] | output[6] << 8;
        if (top <= 0 || on >= top) return false;
        min = on;
        max = top;
        return true;
    }

    // ── Light sensor ──

    private static void StartAutomatic()
    {
        lock (gate)
        {
            if (sensorTimer != null) return;
            sensorTimer = new Timer(delegate { Sample(); }, null, 0, 2000);
        }
    }

    private static void StopAutomatic()
    {
        lock (gate)
        {
            if (sensorTimer != null) { sensorTimer.Dispose(); sensorTimer = null; }
            ambientFactor = 1;
            smoothedLux = -1;
        }
    }

    private static void Sample()
    {
        double lux;
        try { lux = ReadLux(); }
        catch (Exception) { lux = -1; }
        if (lux < 0) return;   // no sensor: the user's level as it is
        lock (gate)
        {
            // Smooth out flicker and a hand passing over the sensor.
            smoothedLux = smoothedLux < 0 ? lux : smoothedLux * 0.7 + lux * 0.3;
            ambientFactor = Factor(smoothedLux);
        }
        Apply(500);
    }

    // Full brightness up to 20 lux (a dim room), off from 400 lux (bright indoor light or daylight),
    // and a smooth fade between, on a log scale as the eye sees it.
    internal static double Factor(double lux)
    {
        const double Dark = 20, Bright = 400;
        if (lux <= Dark) return 1;
        if (lux >= Bright) return 0;
        return 1 - Math.Log(lux / Dark) / Math.Log(Bright / Dark);
    }

    private static double ReadLux()
    {
        if (sensor == null)
        {
            sensor = Windows.Devices.Sensors.LightSensor.GetDefault();
            if (sensor == null) { sensor = new object(); return -1; }
        }
        var s = sensor as Windows.Devices.Sensors.LightSensor;
        if (s == null) return -1;
        Windows.Devices.Sensors.LightSensorReading r = s.GetCurrentReading();
        return r == null ? -1 : r.IlluminanceInLux;
    }

    private static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

    private static bool Io(uint code, byte[] input, byte[] output)
    {
        using (SafeFileHandle h = CreateFile(Device, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (h.IsInvalid) return false;
            uint returned;
            return DeviceIoControl(h, code, input, input == null ? 0u : (uint)input.Length, output, output == null ? 0u : (uint)output.Length, out returned, IntPtr.Zero);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
