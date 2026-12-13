using System;
using System.Runtime.InteropServices;
using System.Threading;

// Like macOS: the Touch Bar dims after a minute without input and turns off after five, and
// lights up again at the next key press, trackpad movement or touch on the bar. The level the
// user chose is read back from the bar and put back unchanged.
internal static class TouchBarIdle
{
    private const int DimAfterMs = 60000, OffAfterMs = 5 * 60000;
    private static Thread worker;
    private static int lastTouch = Environment.TickCount;
    private static TouchBarBacklightMode? chosen;    // the user's level while we have it dimmed
    private static TouchBarBacklightMode applied;
    private static readonly AutoResetEvent poke = new AutoResetEvent(false);

    internal static void Start()
    {
        if (worker != null || System.Diagnostics.Process.GetCurrentProcess().SessionId == 0) return;
        worker = new Thread(Run) { IsBackground = true, Name = "Touch Bar idle", Priority = ThreadPriority.BelowNormal };
        worker.Start();
    }

    // A finger on the bar counts as activity even though it isn't Windows input.
    internal static void Touched() { lastTouch = Environment.TickCount; if (chosen.HasValue) poke.Set(); }

    // The user set a level from the app: that is now the level to come back to.
    internal static void UserChanged() { chosen = null; }

    private static void Run()
    {
        while (true)
        {
            try
            {
                uint idle = Math.Min(IdleMs(), (uint)(Environment.TickCount - lastTouch));
                TouchBarBacklightMode? want = idle >= OffAfterMs ? TouchBarBacklightMode.Off
                    : idle >= DimAfterMs ? TouchBarBacklightMode.IdleDim : (TouchBarBacklightMode?)null;
                if (want.HasValue && !chosen.HasValue)
                {
                    using (var bar = TouchBarBacklight.Open())
                    {
                        TouchBarBacklightMode mode = bar.ReadMode();
                        // Already off (the user's choice), or dimmer than idle-dim: leave it alone.
                        if (mode != TouchBarBacklightMode.Off && mode != TouchBarBacklightMode.Dim)
                        {
                            chosen = mode;
                            bar.SetMode(applied = want.Value);
                        }
                    }
                }
                else if (want.HasValue && chosen.HasValue && applied != want.Value)
                {
                    using (var bar = TouchBarBacklight.Open()) bar.SetMode(applied = want.Value);
                }
                else if (!want.HasValue && chosen.HasValue)
                {
                    using (var bar = TouchBarBacklight.Open()) bar.SetMode(chosen.Value);
                    chosen = null;
                }
            }
            catch (Exception) { chosen = null; }   // bar not there (driver setup, sleep): try again later
            // Dimmed: check often so it lights up the moment it's used.
            poke.WaitOne(chosen.HasValue ? 150 : 2000);
        }
    }

    private static uint IdleMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.dwTime);
    }

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
