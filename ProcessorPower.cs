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

    internal readonly Guid Plan;
    internal readonly uint Ac;
    internal readonly uint Dc;

    private ProcessorPower(Guid plan, uint ac, uint dc)
    {
        Plan = plan;
        Ac = ac;
        Dc = dc;
    }

    internal static ProcessorPower Read()
    {
        IntPtr pointer;
        Check(PowerGetActiveScheme(IntPtr.Zero, out pointer), "Read active power plan");
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("Windows returned no active power plan.");
        try
        {
            return ReadPlan((Guid)Marshal.PtrToStructure(pointer, typeof(Guid)));
        }
        finally { LocalFree(pointer); }
    }

    private static ProcessorPower ReadPlan(Guid plan)
    {
        Guid group = ProcessorGroup;
        Guid setting = MaximumState;
        uint ac, dc;
        Check(PowerReadACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out ac), "Read plugged-in limit");
        Check(PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out dc), "Read battery limit");
        if (ac > 100 || dc > 100)
            throw new InvalidOperationException("The active power plan reported a limit outside 0–100%.");
        return new ProcessorPower(plan, ac, dc);
    }

    internal ProcessorPower Change(uint ac, uint dc)
    {
        if (ac > 100 || dc > 100)
            throw new ArgumentOutOfRangeException("ac", "Processor limits must be between 0 and 100%.");
        ProcessorPower current = Read();
        if (current.Plan != Plan || current.Ac != Ac || current.Dc != Dc)
            throw new InvalidOperationException("The active power plan or its limits changed. Reopen CPU limits and try again.");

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
            if (Read().Plan != plan)
                throw new InvalidOperationException("The active power plan changed during the update.");
            Check(PowerSetActiveScheme(IntPtr.Zero, ref plan), "Activate updated power plan");
            ProcessorPower actual = Read();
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
                    if (Read().Plan == plan)
                        Check(PowerSetActiveScheme(IntPtr.Zero, ref plan), "Reactivate original settings");
                    ProcessorPower restored = ReadPlan(plan);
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

    private static void RestoreValue(Guid plan, bool onAc, uint value, List<string> failures)
    {
        try { Write(plan, onAc, value); }
        catch (Win32Exception ex) { failures.Add(ex.Message); }
    }

    private static void Write(Guid plan, bool onAc, uint value)
    {
        Guid group = ProcessorGroup;
        Guid setting = MaximumState;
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

internal sealed partial class ControlPanel
{
    private static readonly string CpuProfilesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T2 Control", "CpuProfiles.xml");
    private ProcessorPower previousProcessorPower;
    private ProcessorPower appliedProcessorPower;

    private void ShowProcessorPower()
    {
        ProcessorPower current;
        try { current = ProcessorPower.Read(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "CPU limits");
            return;
        }

        using (var dialog = new Form
        {
            Text = "CPU limits", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(451, 299),
            AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            Font = Font, BackColor = Background, ForeColor = ForeColor
        })
        {
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dialog.Controls.Add(rows);
            AddRow(rows, LabelFor("Maximum processor state in the active Windows power plan (%)", 10, Muted), 37);

            var fields = ButtonRow();
            var ac = new NumericUpDown { Minimum = 0, Maximum = 100, Value = current.Ac, Width = 55, AccessibleName = "Plugged-in limit percent" };
            var dc = new NumericUpDown { Minimum = 0, Maximum = 100, Value = current.Dc, Width = 55, AccessibleName = "Battery limit percent" };
            fields.Controls.Add(new Label { Text = "Plugged in", AutoSize = true });
            fields.Controls.Add(ac);
            fields.Controls.Add(new Label { Text = "On battery", AutoSize = true });
            fields.Controls.Add(dc);
            AddRow(rows, fields, 36);

            var status = LabelFor("Changes stay in the power plan after T2 Control exits.", 10, Muted);
            var store = new CpuProfileStore(CpuProfilesPath);
            var profileRow = ButtonRow();
            var profiles = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Width = 165,
                AccessibleName = "Saved CPU profiles", Margin = new Padding(0, 5, 8, 0)
            };
            var remove = Action("Delete profile");
            var nameRow = ButtonRow();
            var name = new TextBox
            {
                AccessibleName = "CPU profile name", MaxLength = 40,
                Width = 165, Margin = new Padding(0, 5, 8, 0)
            };
            var save = Action("Save profile");
            profileRow.Controls.Add(new Label { Text = "Saved profile", Width = 93, Height = 32, TextAlign = ContentAlignment.MiddleLeft });
            profileRow.Controls.Add(profiles);
            profileRow.Controls.Add(remove);
            nameRow.Controls.Add(new Label { Text = "Profile name", Width = 93, Height = 32, TextAlign = ContentAlignment.MiddleLeft });
            nameRow.Controls.Add(name);
            nameRow.Controls.Add(save);
            AddRow(rows, profileRow, 43);
            AddRow(rows, nameRow, 43);
            Action<List<CpuProfile>> populate = values =>
            {
                profiles.Items.Clear();
                profiles.Items.AddRange(values.ToArray());
                remove.Enabled = false;
            };
            profiles.SelectedIndexChanged += delegate
            {
                var selected = profiles.SelectedItem as CpuProfile;
                remove.Enabled = selected != null;
                if (selected == null)
                    return;
                name.Text = selected.Name;
                ac.Value = selected.PluggedIn;
                dc.Value = selected.Battery;
                status.Text = "Profile loaded. Select Apply to update the active power plan.";
            };
            try { populate(store.Load()); }
            catch (Exception ex)
            {
                status.Text = ex.Message;
                remove.Enabled = false;
            }
            save.Click += delegate
            {
                try
                {
                    populate(store.Update(name.Text, (uint)ac.Value, (uint)dc.Value, false));
                    status.Text = "Profile saved.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            remove.Click += delegate
            {
                var selected = profiles.SelectedItem as CpuProfile;
                if (selected == null || MessageBox.Show(dialog, "Delete “" + selected.Name + "”?",
                    "Delete CPU profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                try
                {
                    populate(store.Update(selected.Name, 0, 0, true));
                    name.Clear();
                    status.Text = "Profile deleted.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            AddRow(rows, status, 56);
            var actions = ButtonRow();
            var apply = Action("Apply", true);
            var undo = Action("Undo last change");
            var close = Action("Close");
            close.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(apply);
            actions.Controls.Add(undo);
            actions.Controls.Add(close);
            AddRow(rows, actions, 45);
            dialog.CancelButton = close;

            undo.Enabled = MatchesLastApply(current);
            apply.Click += delegate
            {
                try
                {
                    ProcessorPower old = current;
                    current = current.Change((uint)ac.Value, (uint)dc.Value);
                    if (old.Ac != current.Ac || old.Dc != current.Dc)
                    {
                        previousProcessorPower = old;
                        appliedProcessorPower = current;
                    }
                    undo.Enabled = MatchesLastApply(current);
                    status.Text = "Windows confirmed both limits.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            undo.Click += delegate
            {
                try
                {
                    current = current.Change(previousProcessorPower.Ac, previousProcessorPower.Dc);
                    previousProcessorPower = appliedProcessorPower = null;
                    ac.Value = current.Ac;
                    dc.Value = current.Dc;
                    undo.Enabled = false;
                    status.Text = "Previous limits restored.";
                }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            dialog.ShowDialog(this);
        }
    }

    private bool MatchesLastApply(ProcessorPower current)
    {
        return appliedProcessorPower != null && current.Plan == appliedProcessorPower.Plan
            && current.Ac == appliedProcessorPower.Ac && current.Dc == appliedProcessorPower.Dc;
    }
}
