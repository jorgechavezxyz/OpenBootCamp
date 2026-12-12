using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class ProcessorPower
{
    // Windows power profile interop adapted from BootCampPerformanceControl.
    // Copyright (c) 2026 MK Universal Solutions LTD. MIT license, see bundled notice.
    private static readonly Guid ProcessorGroup = new Guid("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MaximumState = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");

    private static readonly Guid EnergyPreference = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");

    private readonly Guid settingId;
    internal readonly Guid Plan;
    internal readonly uint Ac;
    internal readonly uint Dc;

    private ProcessorPower(Guid plan, Guid settingId, uint ac, uint dc)
    {
        this.settingId = settingId;
        Plan = plan;
        Ac = ac;
        Dc = dc;
    }

    internal static ProcessorPower Read() { return ReadActive(MaximumState); }

    internal static ProcessorPower ReadEnergyPreference() { return ReadActive(EnergyPreference); }

    private static ProcessorPower ReadActive(Guid setting)
    {
        IntPtr pointer;
        Check(PowerGetActiveScheme(IntPtr.Zero, out pointer), "Read active power plan");
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("Windows returned no active power plan.");
        try
        {
            return ReadPlan((Guid)Marshal.PtrToStructure(pointer, typeof(Guid)), setting);
        }
        finally { LocalFree(pointer); }
    }

    private static ProcessorPower ReadPlan(Guid plan, Guid setting)
    {
        Guid group = ProcessorGroup;
        uint ac, dc;
        Check(PowerReadACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out ac), "Read plugged-in limit");
        Check(PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out dc), "Read battery limit");
        if (ac > 100 || dc > 100)
            throw new InvalidOperationException("The active power plan reported a limit outside 0–100%.");
        return new ProcessorPower(plan, setting, ac, dc);
    }

    internal ProcessorPower Change(uint ac, uint dc)
    {
        if (ac > 100 || dc > 100)
            throw new ArgumentOutOfRangeException("ac", "Processor limits must be between 0 and 100%.");
        ProcessorPower current = ReadActive(settingId);
        if (current.Plan != Plan || current.Ac != Ac || current.Dc != Dc)
            throw new InvalidOperationException("The active power plan or its limits changed. Reopen the power control and try again.");

        if (ac == Ac && dc == Dc) return current;

        bool wroteAc = false;
        bool wroteDc = false;
        Guid plan = Plan;
        try
        {
            if (ac != Ac)
            {
                Write(plan, true, ac);
                wroteAc = true;
            }
            if (dc != Dc)
            {
                Write(plan, false, dc);
                wroteDc = true;
            }
            if (ReadActive(settingId).Plan != plan)
                throw new InvalidOperationException("The active power plan changed during the update.");
            Check(PowerSetActiveScheme(IntPtr.Zero, ref plan), "Activate updated power plan");
            ProcessorPower actual = ReadActive(settingId);
            if (actual.Plan != plan || actual.Ac != ac || actual.Dc != dc)
                throw new InvalidOperationException("Windows did not confirm both requested limits.");
            return actual;
        }
        catch (Exception error)
        {
            var failures = new List<string>();
            if (wroteAc)
                RestoreValue(plan, true, Ac, failures);
            if (wroteDc)
                RestoreValue(plan, false, Dc, failures);

            if (wroteAc || wroteDc)
            {
                try
                {
                    if (ReadActive(settingId).Plan == plan)
                        Check(PowerSetActiveScheme(IntPtr.Zero, ref plan), "Reactivate original settings");
                    ProcessorPower restored = ReadPlan(plan, settingId);
                    if (restored.Ac != Ac || restored.Dc != Dc)
                        failures.Add("Windows did not confirm the previous values.");
                }
                catch (Exception restoreError) { failures.Add(restoreError.Message); }
            }
            if (failures.Count > 0)
                throw new InvalidOperationException(error.Message + " Rollback incomplete. " + String.Join(" ", failures), error);
            throw;
        }
    }

    private void RestoreValue(Guid plan, bool onAc, uint value, List<string> failures)
    {
        try { Write(plan, onAc, value); }
        catch (Win32Exception ex) { failures.Add(ex.Message); }
    }

    // "Processor performance boost mode": 0 disabled, 1 enabled, 2 aggressive. Written for AC and battery.
    private static readonly Guid BoostMode = new Guid("be337238-0d82-4146-a960-4f3749d470c7");

    internal static uint ReadBoost()
    {
        IntPtr pointer;
        Check(PowerGetActiveScheme(IntPtr.Zero, out pointer), "Read active power plan");
        Guid plan;
        try { plan = (Guid)Marshal.PtrToStructure(pointer, typeof(Guid)); }
        finally { LocalFree(pointer); }
        Guid group = ProcessorGroup, setting = BoostMode;
        uint value;
        Check(SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline
            ? PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out value)
            : PowerReadACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out value), "Read boost mode");
        return value;
    }

    internal static void SetBoost(uint mode)
    {
        IntPtr pointer;
        Check(PowerGetActiveScheme(IntPtr.Zero, out pointer), "Read active power plan");
        Guid plan;
        try { plan = (Guid)Marshal.PtrToStructure(pointer, typeof(Guid)); }
        finally { LocalFree(pointer); }
        Guid group = ProcessorGroup, setting = BoostMode;
        Check(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, mode), "Set boost mode");
        Check(PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, mode), "Set boost mode");
        Check(PowerSetActiveScheme(IntPtr.Zero, ref plan), "Activate power plan");
    }

    private void Write(Guid plan, bool onAc, uint value)
    {
        Guid group = ProcessorGroup;
        Guid setting = settingId;
        uint result = onAc
            ? PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, value);
        Check(result, onAc ? "Set plugged-in limit" : "Set battery limit");
    }

    private static void Check(uint code, string operation)
    {
        if (code != 0)
            throw new Win32Exception((int)code, operation + " failed. " + new Win32Exception((int)code).Message);
    }

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}

