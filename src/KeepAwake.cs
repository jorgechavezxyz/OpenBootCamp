using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Keep awake (like Caffeine): asks Windows not to sleep, and optionally not to turn the screen off,
// until turned off or a timer runs out. Windows only honours the request while this process runs,
// so quitting the app always lets the Mac sleep again. Closing the lid can still sleep the Mac,
// depending on the Windows lid setting.
internal static class KeepAwake
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001, DisplayRequired = 0x00000002;

    private static Timer timer;
    internal static bool Active { get; private set; }
    internal static bool KeepScreenOn { get; private set; }
    internal static DateTime? Until { get; private set; }   // null: until turned off
    internal static event Action Changed;

    // Call on the UI thread: the request belongs to the calling thread, and the UI thread lives as long as the app.
    internal static void Start(TimeSpan? duration, bool keepScreenOn)
    {
        KeepScreenOn = keepScreenOn;
        Until = duration.HasValue ? DateTime.Now + duration.Value : (DateTime?)null;
        // Returns the previous state, which is 0 the first time, so it can't signal failure here.
        SetThreadExecutionState(Continuous | SystemRequired | (keepScreenOn ? DisplayRequired : 0));
        Active = true;
        if (timer == null)
        {
            timer = new Timer { Interval = 15000 };   // also refreshes the "time left" text
            timer.Tick += delegate { if (Until.HasValue && DateTime.Now >= Until.Value) Stop(); else Raise(); };
        }
        timer.Enabled = Active;
        Raise();
    }

    internal static void Stop()
    {
        SetThreadExecutionState(Continuous);
        Active = false;
        Until = null;
        if (timer != null) timer.Enabled = false;
        Raise();
    }

    internal static string Describe()
    {
        if (!Active) return "Off";
        string what = KeepScreenOn ? "Mac and screen awake" : "Mac awake";
        if (!Until.HasValue) return what + " until turned off";
        TimeSpan left = Until.Value - DateTime.Now;
        return what + " until " + Until.Value.ToString("t") + " (" + (left.TotalMinutes < 60
            ? Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)) + " min left)"
            : left.Hours + " h " + left.Minutes.ToString("00") + " min left)");
    }

    // The same menu for the tray icon and the main window's settings.
    internal static ToolStripMenuItem MenuItem()
    {
        var item = new ToolStripMenuItem(Active ? "Keep awake: on" : "Keep awake") { Checked = Active, ToolTipText = Describe() };
        Action<string, TimeSpan?> add = (text, duration) =>
        {
            var choice = new ToolStripMenuItem(text);
            choice.Click += delegate { Start(duration, Active ? KeepScreenOn : DefaultScreenOn); };
            item.DropDownItems.Add(choice);
        };
        add("Until turned off", null);
        add("For 30 minutes", TimeSpan.FromMinutes(30));
        add("For 1 hour", TimeSpan.FromHours(1));
        add("For 2 hours", TimeSpan.FromHours(2));
        add("For 4 hours", TimeSpan.FromHours(4));
        item.DropDownItems.Add(new ToolStripSeparator());
        var screen = new ToolStripMenuItem("Keep the screen on too") { Checked = Active ? KeepScreenOn : DefaultScreenOn };
        screen.Click += delegate
        {
            if (Active)
            {
                // Keep the current end time; if it has just passed, end instead of starting a negative timer.
                TimeSpan? left = Until.HasValue ? Until.Value - DateTime.Now : (TimeSpan?)null;
                DefaultScreenOn = !KeepScreenOn;   // the button reuses the last choice
                if (left.HasValue && left.Value <= TimeSpan.Zero) Stop(); else Start(left, DefaultScreenOn);
            }
            else DefaultScreenOn = !DefaultScreenOn;
        };
        item.DropDownItems.Add(screen);
        var off = new ToolStripMenuItem("Turn off") { Enabled = Active };
        off.Click += delegate { Stop(); };
        item.DropDownItems.Add(off);
        if (Active) item.DropDownItems.Insert(0, new ToolStripMenuItem(Describe()) { Enabled = false });
        if (Active) item.DropDownItems.Insert(1, new ToolStripSeparator());
        return item;
    }

    internal static bool DefaultScreenOn = true;

    private static void Raise() { Action handler = Changed; if (handler != null) handler(); }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
