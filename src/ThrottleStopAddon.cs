using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

// Optional ThrottleStop add-on. openbootcamp has no way to change BD PROCHOT itself (PawnIO does
// not allow that register), so it can drive one pinned copy of ThrottleStop that the user downloads.
// openbootcamp keeps the copy in its own folder, writes ThrottleStop's whole settings file, and
// turns on only BD PROCHOT control. Every other ThrottleStop feature stays at its default (off),
// so nothing collides with openbootcamp's power limits, Speed Shift or turbo settings.
internal static class ThrottleStopAddon
{
    internal const string Version = "9.7.3";
    // TechPowerUp's published SHA-256 of ThrottleStop_9.7.3.zip, and of the ThrottleStop.exe inside it.
    internal const string ZipSha256 = "7B5E1A650A845CDAB200BD6A7766D8F56AE458F633A6F2F3DF5A9EC72847098A";
    internal const string ExeSha256 = "52D86D3D0EC54D3B2F4FB7BD87DD44111EB770719AF03AED3071935A62312BA2";
    internal const string DocsUrl = Probes.Repo + "/blob/main/docs/THROTTLESTOP.md";
    private const long MaxFile = 16L << 20;
    private const long ZipSize = 1797702, ExeSize = 4040192;   // exact sizes of the pinned files: skip hashing anything else
    private const string TaskName = @"openbootcamp\ThrottleStop";
    private const string KeyPath = @"SOFTWARE\openbootcamp\ThrottleStop";

    // Options1 bits, mapped on 9.7.3: 0x20 = BD PROCHOT enabled, 0x2000 = "Turn On" (apply settings).
    internal const uint DefaultOptions = 0x00300120, BdProchotBit = 0x20, TurnOnBit = 0x2000;

    internal static string Folder { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "throttlestop"); } }
    internal static string ExePath { get { return Path.Combine(Folder, "ThrottleStop.exe"); } }
    private static string IniPath { get { return Path.Combine(Folder, "ThrottleStop.ini"); } }

    internal static bool Installed { get { return File.Exists(ExePath); } }

    internal static bool BdProchotOff
    {
        get
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(KeyPath))
                    return k != null && Convert.ToInt32(k.GetValue("BdProchotOff", 0)) == 1;
            }
            catch (Exception) { return false; }
        }
    }

    // Our copy is running; otherCopy: a ThrottleStop from anywhere else is (two copies fight).
    internal static bool Running(out bool otherCopy)
    {
        otherCopy = false;
        bool ours = false;
        foreach (Process p in Process.GetProcessesByName("ThrottleStop"))
            using (p)
            {
                if (IsOurs(p)) ours = true;
                else otherCopy = true;
            }
        return ours;
    }

    // Compares the process's image path. QueryFullProcessImageName works on elevated processes
    // from a normal one (Process.MainModule does not).
    private static bool IsOurs(Process p)
    {
        IntPtr h = OpenProcess(0x1000, false, p.Id);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return false;
        try
        {
            var path = new StringBuilder(1024);
            int size = path.Capacity;
            return QueryFullProcessImageName(h, 0, path, ref size)
                && String.Equals(path.ToString(), ExePath, StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(h); }
    }

    // ── Finding and checking the user's download ──

    internal static string Sha256(byte[] data)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    private static byte[] ReadSmall(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxFile || info.Length == 0) return null;
        return File.ReadAllBytes(path);
    }

    // "zip", "exe", or null if the file is not exactly the pinned release. Identified by content, not name.
    internal static string Identify(byte[] data)
    {
        if (data == null) return null;
        string hash = Sha256(data);
        if (String.Equals(hash, ZipSha256, StringComparison.OrdinalIgnoreCase)) return "zip";
        if (String.Equals(hash, ExeSha256, StringComparison.OrdinalIgnoreCase)) return "exe";
        return null;
    }

    internal static string Identify(string path)
    {
        try { return Identify(ReadSmall(path)); } catch (Exception) { return null; }
    }

    // Looks on the Desktop and in Downloads (top level only) for the pinned zip or exe.
    internal static string Find()
    {
        var folders = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) };
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0) folders.Add(Path.Combine(profile, "Downloads"));
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            string[] files;
            try { files = Directory.GetFiles(folder); } catch (Exception) { continue; }
            foreach (string f in files)
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".zip" && ext != ".exe") continue;
                long size;
                try { size = new FileInfo(f).Length; } catch (Exception) { continue; }
                if ((size == ZipSize || size == ExeSize) && Identify(f) != null) return f;
            }
        }
        return null;
    }

    // The exe from the pinned zip or exe bytes; null if anything does not match.
    internal static byte[] ExtractExe(byte[] data)
    {
        string kind = Identify(data);
        if (kind == "exe") return data;
        if (kind != "zip") return null;
        using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                if (!String.Equals(e.Name, "ThrottleStop.exe", StringComparison.OrdinalIgnoreCase) || e.Length > MaxFile) continue;
                using (Stream s = e.Open())
                using (var m = new MemoryStream())
                {
                    s.CopyTo(m);
                    byte[] exe = m.ToArray();
                    return Identify(exe) == "exe" ? exe : null;
                }
            }
        return null;
    }

    // ── ThrottleStop's settings file ──

    // ThrottleStop 9.7.3's own fresh settings file: every optional feature off, power-limit controls
    // disabled, one profile, no battery profile switching, no hotkeys, no log.
    private static readonly string[] DefaultIni =
    {
        "[ThrottleStop]",
        "StartFailed=0",
        "DTSAlarm=1",
        "GPUAlarm=105",
        "LowBattPercent=0",
        "Profile=0",
        "ProfileName1=Performance",
        "ProfileName2=Game",
        "ProfileName3=Internet",
        "ProfileName4=Battery",
        "Options1=0x00300120",
        "Options2=0x00300120",
        "Options3=0x00300120",
        "Options4=0x00300120",
        "DutyCycle1=16",
        "DutyCycle2=16",
        "DutyCycle3=16",
        "DutyCycle4=16",
        "EIST=15",
        "DTSButton=0",
        "ColorIndex=0",
        "CPUColor=0xFFFFFF",
        "GPUColor=0xFFFFFF",
        "CPUMHzColor=0xFFFFFF",
        "PowerColor=0xFFFFFF",
        "MainIcon=1",
        "CPUIcon=0",
        "GPUIcon=0",
        "CPUMHzIcon=0",
        "PowerIcon=0",
        "GridLines=1",
        "BlackIcon=0",
        "LogoMin=1",
        "TaskBar=0",
        "NoTitleBar=0",
        "ZeroChipset=0",
        "TimePeriodAC=16",
        "NewWinProfile=0x000000",
        "NewCStateLimit=0x8888",
        "HaswellOverclock=0",
        "WDBoost=1",
        "BatteryMonitoring=0",
        "DCExitTime=0",
        "BeforeRunProgram=15",
        "BatteryButton=0",
        "PSMinimum=35",
        "Payload1=0x1700",
        "Payload2=0x1700",
        "Payload3=0x1700",
        "Payload4=0x1700",
        "DisableSafeStart=0",
        "EnPerfPref0=128",
        "EnPerfPref1=128",
        "EnPerfPref2=128",
        "EnPerfPref3=128",
        "SSTEPP=0",
        "Color00=0x202020",
        "Color01=0xFFFFFF",
        "Color02=0x293DA3",
        "Color03=0x1F199F",
        "Color04=0x0000E8",
        "Color05=0x303030",
        "Color06=0xFFFFFF",
        "Color07=0x293DA3",
        "Color08=0x202020",
        "Color09=0xFFFFFF",
        "Color10=0x202020",
        "Color11=0xFFFFFF",
        "Color12=0xDD5496",
        "Color13=0xDD3E8B",
        "Color14=0xE85CA2",
        "Color15=0x404040",
        "Color16=0xFFFFFF",
        "Color17=0xDD3E8B",
        "Color18=0x202020",
        "Color19=0xFFFFFF",
        "Color20=0xF0F0F0",
        "Color21=0x000000",
        "Color22=0xDCDCDC",
        "Color23=0xDCDCDC",
        "Color24=0x000000",
        "Color25=0xE1E1E1",
        "Color26=0x000000",
        "Color27=0xD77800",
        "Color28=0xFFFFFF",
        "Color29=0x000000",
        "Color30=0x202020",
        "Color31=0xFFFFFF",
        "Color32=0x293DA3",
        "Color33=0x1F199F",
        "Color34=0x0000E8",
        "Color35=0x303030",
        "Color36=0xFFFFFF",
        "Color37=0x293DA3",
        "Color38=0x202020",
        "Color39=0xFFFFFF",
        "HotKey0=0x0",
        "HotKey1=0x0",
        "HotKey2=0x0",
        "HotKey3=0x0",
        "HotKey4=0x0",
        "MiniMode=0",
        "SuperMiniMode=0",
        "StopMonitoring=0",
        "RowHeight=20",
        "HeadingView=0",
    };

    internal static string BuildIni(bool bdProchotOff, string logFolder)
    {
        uint options = DefaultOptions | TurnOnBit;
        if (bdProchotOff) options &= ~BdProchotBit;
        var b = new StringBuilder();
        foreach (string line in DefaultIni)
        {
            if (line.StartsWith("Options1=", StringComparison.Ordinal))
                b.Append("Options1=0x").Append(options.ToString("X8")).Append("\r\n");
            else
                b.Append(line).Append("\r\n");
            if (line.StartsWith("ProfileName4=", StringComparison.Ordinal))
                b.Append("LogFileDirectory=").Append(logFolder).Append("\r\n");
        }
        return b.ToString();
    }

    // ── Elevated helper: --throttlestop install <file> | apply <0|1> | run | remove [--quiet] ──

    internal static int RunElevated(string[] args)
    {
        bool quiet = Array.IndexOf(args, "--quiet") >= 0;
        try
        {
            string verb = args.Length > 1 ? args[1] : "";
            // "run": after setup upgrades openbootcamp (the service also starts it on its own).
            if (verb == "run") { DeleteOldTask(); Start(); return 0; }
            if (verb == "install" && args.Length > 2) { Install(args[2]); return 0; }
            if (verb == "apply" && args.Length > 2) { Apply(args[2] == "1"); return 0; }
            if (verb == "remove")
            {
                Remove();
                return 0;
            }
            return 2;
        }
        catch (Exception ex)
        {
            TouchBarLog.Write("ThrottleStop add-on: " + ex.Message);
            if (!quiet) MessageBox.Show(ex.Message, "ThrottleStop add-on", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    private static void Install(string source)
    {
        // Read once and check those exact bytes: the file cannot be swapped after the check.
        byte[] exe = ExtractExe(ReadSmall(source));
        if (exe == null)
            throw new InvalidOperationException("That file isn't ThrottleStop " + Version + " from TechPowerUp. Download exactly that version, then try again.");
        Stop();
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(ExePath, exe);
        WriteIni();
        DeleteOldTask();
        Start();
    }

    private static void Apply(bool bdProchotOff)
    {
        if (!Installed) throw new InvalidOperationException("The ThrottleStop add-on isn't set up.");
        using (RegistryKey k = Registry.LocalMachine.CreateSubKey(KeyPath))
            k.SetValue("BdProchotOff", bdProchotOff ? 1 : 0, RegistryValueKind.DWord);
        Stop();
        Start();
    }

    private static void Remove()
    {
        // BD PROCHOT stays as ThrottleStop last set it until a restart: turn it back on first,
        // so removing the add-on leaves the Mac exactly as it was.
        if (BdProchotOff && Installed)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(KeyPath))
                    k.SetValue("BdProchotOff", 0, RegistryValueKind.DWord);
                Stop();
                Start();
                System.Threading.Thread.Sleep(5000);   // ThrottleStop applies its settings within a couple of seconds
            }
            catch (Exception ex) { TouchBarLog.Write("ThrottleStop add-on: could not turn BD PROCHOT back on: " + ex.Message); }
        }
        Stop();
        DeleteOldTask();
        try { Registry.LocalMachine.DeleteSubKeyTree(KeyPath, false); } catch (Exception) { }
        // The service may restart ThrottleStop in the moment between; stop it again and retry.
        for (int i = 0; Directory.Exists(Folder); i++)
        {
            try { Directory.Delete(Folder, true); }
            catch (Exception) { if (i >= 4) throw; Stop(); System.Threading.Thread.Sleep(1000); }
        }
    }

    // Rewrites the settings file from the template every time, so a change made in ThrottleStop's
    // own window (or a stale file) never survives a start.
    private static void WriteIni()
    {
        File.WriteAllText(IniPath, BuildIni(BdProchotOff, Path.Combine(Folder, "Logs")), Encoding.ASCII);
    }

    // Starts our copy on a private desktop: its window never appears on the user's desktop, takes
    // no focus, and has no tray icon (the notification area exists only on the user's desktop).
    private static void Start()
    {
        if (!Installed) return;
        // Setup, sign-in, wake and the watchdog can each launch a start at nearly the same moment, from
        // separate processes: one at a time, or both would see "not running" and start two copies.
        using (var once = new System.Threading.Mutex(false, @"Global\openbootcamp.ThrottleStopStart"))
        {
            try { if (!once.WaitOne(30000)) return; }
            catch (System.Threading.AbandonedMutexException) { }
            try { StartLocked(); }
            finally { once.ReleaseMutex(); }
        }
    }

    private static void StartLocked()
    {
        bool other;
        if (Running(out other)) return;
        // Another ThrottleStop (the user's own) would fight ours over the same settings.
        if (other) throw new InvalidOperationException("Another copy of ThrottleStop is running. Close it so the add-on can start its own.");
        if (Identify(ExePath) != "exe") throw new InvalidOperationException("The ThrottleStop copy in openbootcamp's folder was changed. Remove the add-on and set it up again.");
        WriteIni();
        IntPtr desktop = CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* GENERIC_ALL */, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new InvalidOperationException("Could not create ThrottleStop's hidden desktop (" + Marshal.GetLastWin32Error() + ").");
        try
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = @"WinSta0\" + DesktopName };
            PROCESS_INFORMATION pi;
            // Start ThrottleStop outside any job its starter runs in (setup, Task Scheduler), so it isn't
            // ended when that program exits. Outside a job the flag is ignored.
            const uint BreakawayFromJob = 0x01000000;
            const uint Suspended = 0x4;
            if (!CreateProcess(ExePath, null, IntPtr.Zero, IntPtr.Zero, false, BreakawayFromJob | Suspended, IntPtr.Zero, Folder, ref si, out pi)
                && !CreateProcess(ExePath, null, IntPtr.Zero, IntPtr.Zero, false, Suspended, IntPtr.Zero, Folder, ref si, out pi))   // a job that forbids breakaway
                throw new InvalidOperationException("Could not start ThrottleStop (" + Marshal.GetLastWin32Error() + ").");
            // Sandbox it before it runs a single instruction; if that fails, it doesn't run at all.
            string sandbox = Sandbox(pi.hProcess);
            if (sandbox != null)
            {
                TerminateProcess(pi.hProcess, 1);
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                throw new InvalidOperationException("Could not sandbox ThrottleStop (" + sandbox + "), so it wasn't started.");
            }
            ResumeThread(pi.hThread);
            TouchBarLog.Write("ThrottleStop add-on: started ThrottleStop (pid " + pi.dwProcessId + ").");
            // The desktop lives as long as ThrottleStop uses it; wait until it has, then drop our handle.
            WaitForInputIdle(pi.hProcess, 15000);
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
        finally { CloseDesktop(desktop); }
    }

    // A job object that holds ThrottleStop to what the add-on needs: no other programs (its "run a
    // program" options), no clipboard, no changes to Windows settings, the display, other programs'
    // windows or other desktops, no sign-out or shutdown, and it dies rather than hang on a crash.
    // The job lives as long as ThrottleStop does; Windows closes it with the last process.
    private static string Sandbox(IntPtr process)
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return "job " + Marshal.GetLastWin32Error();
        try
        {
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.Basic.LimitFlags = 0x8 /* ACTIVE_PROCESS */ | 0x400 /* DIE_ON_UNHANDLED_EXCEPTION */;
            limits.Basic.ActiveProcessLimit = 1;
            int size = Marshal.SizeOf(limits);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, buffer, false);
                if (!SetInformationJobObject(job, 9 /* ExtendedLimitInformation */, buffer, (uint)size)) return "limits " + Marshal.GetLastWin32Error();
                // HANDLES, READ/WRITECLIPBOARD, SYSTEMPARAMETERS, DISPLAYSETTINGS, GLOBALATOMS, DESKTOP, EXITWINDOWS
                Marshal.WriteInt32(buffer, 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20 | 0x40 | 0x80);
                if (!SetInformationJobObject(job, 4 /* BasicUIRestrictions */, buffer, 4)) return "UI limits " + Marshal.GetLastWin32Error();
            }
            finally { Marshal.FreeHGlobal(buffer); }
            if (!AssignProcessToJobObject(job, process)) return "assign " + Marshal.GetLastWin32Error();
            return null;
        }
        finally { CloseHandle(job); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic;
        public IO_COUNTERS Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);

    // Ends our copy. It has no visible window to close, and its settings file is rewritten on every start.
    private static void Stop()
    {
        foreach (Process p in Process.GetProcessesByName("ThrottleStop"))
            using (p)
                if (IsOurs(p))
                    try { p.Kill(); p.WaitForExit(5000); } catch (Exception) { }
    }

    private const string DesktopName = "openbootcamp.ThrottleStop";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string app, string commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit,
        uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern uint WaitForInputIdle(IntPtr process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private static readonly object gate = new object();

    // Called by openbootcamp's background service (SYSTEM, from boot): starts ThrottleStop if it
    // isn't running (at boot and every few minutes, so a crash is recovered), or restarts it after
    // sleep so BD PROCHOT is applied again. Does nothing when the add-on isn't set up.
    // Set by the service's guard when ThrottleStop changed anything but BD PROCHOT: stays stopped
    // until Windows restarts.
    internal static bool Blocked { get; private set; }
    internal static void Block()
    {
        lock (gate) { Blocked = true; try { Stop(); } catch (Exception) { } }
    }

    internal static void Keep(bool restart)
    {
        if (!Installed || Blocked) return;
        lock (gate)
        {
            try
            {
                // After wake, bring it back in the session it ran in (after fast user switching that
                // may not be the one on screen).
                int session = -1;
                if (restart) { session = OurSession(); Stop(); }
                bool other;
                if (Running(out other) || other) return;   // ours is up, or the user runs their own copy
                if (Process.GetCurrentProcess().SessionId != 0) Start();
                // ThrottleStop won't run as SYSTEM in session 0: start it in the signed-in user's
                // session with that user's administrator token, the same way the app does.
                else StartInUserSession(session);
            }
            catch (Exception ex) { TouchBarLog.Write("ThrottleStop add-on: " + ex.Message); }
        }
    }

    private static int OurSession()
    {
        foreach (Process p in Process.GetProcessesByName("ThrottleStop"))
            using (p)
                if (IsOurs(p)) return p.SessionId;
        return -1;
    }

    private static void StartInUserSession(int preferred)
    {
        IntPtr user, token = IntPtr.Zero, env = IntPtr.Zero;
        if (!(preferred > 0 && WTSQueryUserToken((uint)preferred, out user)))
        {
            uint session = WTSGetActiveConsoleSessionId();
            if (session == 0xFFFFFFFF || !WTSQueryUserToken(session, out user)) return;   // nobody signed in yet
        }
        try
        {
            // The elevated half of an administrator's token; a standard user can't run ThrottleStop.
            var linked = new byte[IntPtr.Size];
            int size;
            // With UAC turned off there is no linked token: the user's token is already the full one
            // (for a standard user the start then fails and is logged).
            IntPtr run = user;
            if (GetTokenInformation(user, 19 /* TokenLinkedToken */, linked, linked.Length, out size))
                run = token = IntPtr.Size == 8 ? (IntPtr)BitConverter.ToInt64(linked, 0) : (IntPtr)BitConverter.ToInt32(linked, 0);
            else
            {
                // No linked token: UAC is off (fine if the user is an administrator) or a standard user
                // is signed in, who can't run ThrottleStop: then don't try every few minutes.
                var elevated = new byte[4];
                if (!GetTokenInformation(user, 20 /* TokenElevation */, elevated, 4, out size) || BitConverter.ToInt32(elevated, 0) == 0)
                {
                    if (!standardUserLogged) TouchBarLog.Write("ThrottleStop add-on: the signed-in user isn't an administrator; ThrottleStop needs one.");
                    standardUserLogged = true;
                    return;
                }
            }
            standardUserLogged = false;
            // The user's own environment (TEMP, profile), not SYSTEM's.
            if (!CreateEnvironmentBlock(out env, run, false)) env = IntPtr.Zero;
            var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = @"WinSta0\Default" };
            PROCESS_INFORMATION pi;
            string command = "\"" + Application.ExecutablePath + "\" --throttlestop run --quiet";
            if (!CreateProcessAsUser(run, null, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /* CREATE_NO_WINDOW */ | (env != IntPtr.Zero ? 0x400u /* CREATE_UNICODE_ENVIRONMENT */ : 0), env, Folder, ref si, out pi))
                throw new InvalidOperationException("Could not start the add-on in the user's session (" + Marshal.GetLastWin32Error() + ").");
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (token != IntPtr.Zero) CloseHandle(token);
            CloseHandle(user);
        }
    }
    private static bool standardUserLogged;
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, byte[] info, int length, out int returned);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUser(IntPtr token, string app, string commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit,
        uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);

    // 0.4.4 started ThrottleStop from a sign-in task; the service does it now.
    private static void DeleteOldTask() { Schtasks("/delete /tn \"" + TaskName + "\" /f", true); }

    private static void Schtasks(string arguments, bool ignoreFailure = false)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        { UseShellExecute = false, CreateNoWindow = true };
        using (Process p = Process.Start(info))
        {
            p.WaitForExit(30000);
            if (!ignoreFailure && p.ExitCode != 0) throw new InvalidOperationException("Could not set up ThrottleStop to start at sign-in (schtasks " + p.ExitCode + ").");
        }
    }
}
