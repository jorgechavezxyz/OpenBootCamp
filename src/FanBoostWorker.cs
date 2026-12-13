using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;

internal static class FanBoostWorker
{
    internal static string Start(CancellationToken stop, Action<string> progress, int[][] curves)
    {
        stop.ThrowIfCancellationRequested();
        using (var parent = Process.GetCurrentProcess())
        {
            string arguments = "--fan-boost-worker " + parent.Id.ToString(CultureInfo.InvariantCulture)
                + " " + parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
            if (curves != null)
            {
                CoolingHardware.ValidateCurves(curves);
                foreach (int[] curve in curves)
                    foreach (int point in curve)
                        arguments += " " + point.ToString(CultureInfo.InvariantCulture);
            }
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            using (var worker = Process.Start(start))
            // A worker stuck inside the driver ignores "stop": end it after 20 s, which closes its
            // output and runs the fan restore below.
            using (stop.Register(() =>
            {
                SendStop(worker);
                ThreadPool.QueueUserWorkItem(delegate { try { if (!worker.WaitForExit(20000)) worker.Kill(); } catch (Exception) { } });
            }))
            {
                string result = null;
                string error = null;
                string line;
                while ((line = worker.StandardOutput.ReadLine()) != null)
                {
                    if (line.StartsWith("progress ", StringComparison.Ordinal))
                        progress(line.Substring(9));
                    else if (line.StartsWith("result ", StringComparison.Ordinal))
                        result = line.Substring(7);
                    else if (line.StartsWith("error ", StringComparison.Ordinal))
                        error = line.Substring(6);
                }
                worker.WaitForExit();
                if (worker.ExitCode != 0 || result == null)
                {
                    // The worker may have been killed while fans were manual: restore them here.
                    string restore;
                    try { restore = CoolingHardware.RestoreAutomaticFans(); }
                    catch (Exception ex) { restore = ex.Message; }
                    throw new IOException((error ?? "Fan control worker ended without confirming automatic fan mode.")
                        + (restore == null ? " Automatic fan mode was restored." : " Restoring automatic mode failed: " + restore));
                }
                return result;
            }
        }
    }

    private static void SendStop(Process worker)
    {
        try
        {
            worker.StandardInput.WriteLine("stop");
            worker.StandardInput.Flush();
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
    }

    internal static int Run(string[] args)
    {
        int parentId;
        long parentStart;
        if ((args.Length != 3 && args.Length != 19) || !Int32.TryParse(args[1], out parentId) || !Int64.TryParse(args[2], out parentStart)
            || !Console.IsInputRedirected || !Console.IsOutputRedirected)
        {
            if (Console.IsOutputRedirected) Console.WriteLine("error Invalid fan worker arguments.");
            return 2;
        }

        try
        {
            using (var parent = Process.GetProcessById(parentId))
            using (var stop = new CancellationTokenSource())
            {
                if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != parentStart)
                    return 2;

                int[][] curves = null;
                if (args.Length == 19)
                {
                    curves = new[] { new int[8], new int[8] };
                    for (int i = 0; i < 16; i++)
                        if (!Int32.TryParse(args[i + 3], out curves[i / 8][i % 8]))
                            return 2;
                    CoolingHardware.ValidateCurves(curves);
                }

                var input = new Thread(() => WatchInput(stop)) { IsBackground = true };
                var exit = new Thread(() => WatchParent(parent, stop)) { IsBackground = true };
                input.Start();
                exit.Start();
                string result = CoolingHardware.ControlFans(stop.Token, message => WriteLine("progress", message), curves);
                WriteLine("result", result);
            }
            return 0;
        }
        catch (Exception ex)
        {
            WriteLine("error", ex.Message);
            return 1;
        }
    }

    private static void WatchInput(CancellationTokenSource stop)
    {
        try { Console.In.ReadLine(); }
        catch (IOException) { }
        Cancel(stop);
    }

    private static void WatchParent(Process parent, CancellationTokenSource stop)
    {
        try { parent.WaitForExit(); }
        catch (InvalidOperationException) { }
        Cancel(stop);
    }

    private static void Cancel(CancellationTokenSource stop)
    {
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static void WriteLine(string kind, string message)
    {
        try
        {
            Console.Out.WriteLine(kind + " " + message.Replace('\r', ' ').Replace('\n', ' '));
            Console.Out.Flush();
        }
        catch (IOException) { }
    }
}
