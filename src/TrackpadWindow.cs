using System;
using System.Windows.Forms;

// Trackpad improvements: macOS-style two-finger right click and force click.
internal sealed partial class ControlPanel
{
    private void ShowTrackpadSettings(IWin32Window owner)
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Trackpad", 480, 560))
        {
            const int M = 20, W = 440, I = 34;   // margin, width, indent under a checkbox
            Place(dialog, new Header("\uE962", "Trackpad"), M, 16, W, 30);
            int y = 62;
            var enabled = Place(dialog, new Check("Trackpad improvements"), M, y, W, 28);
            y += 28;
            Place(dialog, new Caption("macOS behaviour on top of Apple's driver; nothing extra installed.", 9, Theme.Muted), M + I, y, W - I, 22);
            y += 40;

            Place(dialog, new Caption("Right click", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            var secondary = Place(dialog, new Check("Click with two fingers to right-click"), M, y, W, 28);
            y += 28;
            Place(dialog, new Caption("Click with two fingers to open menus, like a mouse's right button.", 9, Theme.Muted), M + I, y, W - I, 22);
            y += 40;

            Place(dialog, new Caption("Force click", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            var force = Place(dialog, new Check("Press harder after a click for a force click"), M, y, W, 28);
            y += 38;
            Place(dialog, new Caption("Pressure", 9.5f, Theme.Muted), M + I, y + 9, 90, 22);
            var pressure = Place(dialog, new Segmented(TrackpadGestures.Pressures), M + I + 96, y, W - I - 96, 38);
            y += 50;
            Place(dialog, new Caption("Action", 9.5f, Theme.Muted), M + I, y + 6, 90, 22);
            var action = Place(dialog, Dark.Combo(TrackpadGestures.Actions), M + I + 96, y, W - I - 96, 32);
            y += 46;
            var haptic = Place(dialog, new Check("Feel a deeper click"), M + I, y, W - I, 28);
            y += 28;
            Place(dialog, new Caption("A firm haptic pulse when the force click happens.", 9, Theme.Muted), M + I + I, y, W - I - I, 22);
            y += 44;

            var done = Place(dialog, new FlatButton(null, "Done", true), M + W - 120, y, 120, 36);
            done.Click += delegate { dialog.Close(); };

            enabled.Checked = TrackpadGestures.Enabled;
            secondary.Checked = TrackpadGestures.SecondaryClick;
            force.Checked = TrackpadGestures.ForceClick;
            pressure.SelectedIndex = TrackpadGestures.ForcePressure;
            action.SelectedIndex = TrackpadGestures.ForceAction;
            haptic.Checked = TrackpadGestures.ForceHaptic;
            bool pad = TrackpadGestures.TouchpadPresent, forceOk = TrackpadGestures.ForceTouchSupported;
            if (!forceOk)
            {
                force.Checked = haptic.Checked = false;
                force.Text = "Force click (not available on this trackpad yet)";
            }
            if (!pad)
            {
                enabled.Checked = secondary.Checked = false;
                enabled.Text = "Trackpad improvements (no Precision Touchpad found)";
            }
            Action sync = delegate
            {
                enabled.Enabled = pad;
                secondary.Enabled = pad && enabled.Checked;
                force.Enabled = forceOk && enabled.Checked;
                pressure.Enabled = action.Enabled = haptic.Enabled = forceOk && enabled.Checked && force.Checked;
            };
            sync();
            enabled.CheckedChanged += delegate { TrackpadGestures.Enabled = enabled.Checked; sync(); };
            secondary.CheckedChanged += delegate { TrackpadGestures.SecondaryClick = secondary.Checked; };
            force.CheckedChanged += delegate { TrackpadGestures.ForceClick = force.Checked; sync(); };
            pressure.SelectedChanged += delegate { TrackpadGestures.ForcePressure = pressure.SelectedIndex; };
            action.SelectedIndexChanged += delegate { TrackpadGestures.ForceAction = action.SelectedIndex; };
            haptic.CheckedChanged += delegate { TrackpadGestures.ForceHaptic = haptic.Checked; if (haptic.Checked && !preview) TrackpadGestures.Pulse(0x0F); };
            dialog.ClientSize = new System.Drawing.Size(480, y + 56);
            Theme.ShowScaled(dialog, owner);
        }
    }
}
