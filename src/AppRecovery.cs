using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Crash and hang recovery for the signed-in app.
//  - Crash: an unhandled exception on any thread restarts openbootcamp (UI-thread errors in event
//    handlers are already caught and logged without ending the app).
//  - Hang: a background thread asks the UI thread to answer every few seconds; if it hasn't answered
//    for HangSeconds, openbootcamp is restarted.
// The restarted copy opens in the tray. Fans under openbootcamp's control go back to automatic when
// the old copy ends (the fan worker follows its parent), and the service takes the Touch Bar over
// until the new copy does. At most MaxRestarts in RestartWindow, so a crash at startup can't loop.
internal static class AppRecovery
{
    internal const string RelaunchArg = "--relaunched-after";
    private const int HangSeconds = 90, PingSeconds = 5, MaxRestarts = 3;
    private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(15);
    private static readonly string HistoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openbootcamp", "restarts.txt");

    private static Control ui;
    private static long lastAnswer;   // Stopwatch ticks of the UI thread's last answer
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static int restarting;

    internal static void Start(Control window)
    {
        ui = window;
        lastAnswer = clock.ElapsedTicks;
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            if (e.IsTerminating) Restart("crashed: " + e.ExceptionObject);
        };
        new Thread(Watch) { IsBackground = true, Name = "Hang watch", Priority = ThreadPriority.AboveNormal }.Start();
        TestHooks();
    }

    private static void Watch()
    {
        long loop = clock.ElapsedTicks;
        while (true)
        {
            Thread.Sleep(PingSeconds * 1000);
            long now = clock.ElapsedTicks;
            // Far longer than one ping since the last loop: the Mac slept, or this thread was starved.
            // Not a hang of the UI: start counting again.
            if (Seconds(now - loop) > PingSeconds * 4) lastAnswer = now;
            loop = now;
            Control window = ui;
            if (window == null || window.IsDisposed) return;
            try
            {
                if (window.IsHandleCreated)
                    window.BeginInvoke((Action)delegate { Interlocked.Exchange(ref lastAnswer, clock.ElapsedTicks); });
            }
            catch (InvalidOperationException) { return; }   // window closing
            if (Seconds(now - Interlocked.Read(ref lastAnswer)) > HangSeconds)
                Restart("stopped responding for " + HangSeconds + " seconds");
        }
    }

    private static double Seconds(long ticks) { return ticks / (double)Stopwatch.Frequency; }

    private static void Restart(string reason)
    {
        if (Interlocked.Exchange(ref restarting, 1) != 0) return;
        try
        {
            TouchBarLog.Write("openbootcamp " + reason);
            if (!AllowedNow())
            {
                TouchBarLog.Write("Not restarting: " + MaxRestarts + " restarts in the last " + RestartWindow.TotalMinutes + " minutes.");
                Interlocked.Exchange(ref restarting, 0);   // a later hang may still be recovered
                return;   // a crash ends the process anyway; a hang is left for the user to close
            }
            using (Process self = Process.GetCurrentProcess())
            {
                var info = new ProcessStartInfo(Application.ExecutablePath,
                    "--tray " + RelaunchArg + " " + self.Id.ToString(CultureInfo.InvariantCulture)) { UseShellExecute = false };
                info.EnvironmentVariables.Remove("OPENBOOTCAMP_TEST_HANG");   // the restarted copy runs normally
                info.EnvironmentVariables.Remove("OPENBOOTCAMP_TEST_CRASH");
                Process.Start(info).Dispose();
                TouchBarLog.Write("Restarted openbootcamp.");
                self.Kill();   // a hung UI thread can't run a normal exit
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Restart failed: " + ex.Message); Interlocked.Exchange(ref restarting, 0); }
    }

    // Keeps recent restart times; refuses a restart past the limit.
    private static bool AllowedNow()
    {
        DateTime now = DateTime.UtcNow;
        var recent = new System.Collections.Generic.List<DateTime>();
        try
        {
            if (File.Exists(HistoryPath))
                foreach (string line in File.ReadAllLines(HistoryPath))
                {
                    long t;
                    if (Int64.TryParse(line, out t) && t > 0 && t <= now.Ticks && now - new DateTime(t, DateTimeKind.Utc) < RestartWindow)
                        recent.Add(new DateTime(t, DateTimeKind.Utc));
                }
        }
        catch (Exception) { }
        if (recent.Count >= MaxRestarts) return false;
        recent.Add(now);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath));
            File.WriteAllLines(HistoryPath, recent.Select(d => d.Ticks.ToString(CultureInfo.InvariantCulture)).ToArray());
        }
        catch (Exception) { }
        return true;
    }

    // The restarted copy waits for the one it replaces to be gone (it still holds the single-instance lock).
    internal static void WaitForPrevious(string[] args)
    {
        int i = Array.IndexOf(args, RelaunchArg), pid;
        if (i < 0 || i + 1 >= args.Length || !Int32.TryParse(args[i + 1], out pid)) return;
        try { using (Process old = Process.GetProcessById(pid)) old.WaitForExit(15000); }
        catch (ArgumentException) { }   // already gone
        catch (InvalidOperationException) { }
    }

    // For testing on a real Mac: OPENBOOTCAMP_TEST_HANG / OPENBOOTCAMP_TEST_CRASH = seconds after start.
    private static void TestHooks()
    {
        int seconds;
        if (Int32.TryParse(Environment.GetEnvironmentVariable("OPENBOOTCAMP_TEST_HANG"), out seconds) && seconds > 0)
            new Thread(() =>
            {
                Thread.Sleep(seconds * 1000);
                try { ui.BeginInvoke((Action)delegate { Thread.Sleep(Timeout.Infinite); }); } catch (Exception) { }
            }) { IsBackground = true }.Start();
        if (Int32.TryParse(Environment.GetEnvironmentVariable("OPENBOOTCAMP_TEST_CRASH"), out seconds) && seconds > 0)
            new Thread(() => { Thread.Sleep(seconds * 1000); throw new InvalidOperationException("Test crash."); }) { IsBackground = true }.Start();
    }
}
