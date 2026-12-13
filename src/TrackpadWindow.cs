using System;
using System.Windows.Forms;

// Trackpad improvements: macOS-style two-finger right click and force click.
internal sealed partial class ControlPanel
{
    private void ShowTrackpadSettings(IWin32Window owner)
    {
        using (Form dialog = Theme.NewWindow("openbootcamp — Trackpad", 480, 500))
        {
            const int M = 20, W = 440;
            Place(dialog, new Header("", "Trackpad"), M, 16, W, 30);
            int y = 62;
            var enabled = Place(dialog, new Check("Enable trackpad improvements"), M, y, W, 28);
            y += 40;
            var secondary = Place(dialog, new Check("Two-finger click is a right click"), M, y, W, 28);
            y += 28;
            Place(dialog, new Caption("Hold and drag for a right-button drag, e.g. to turn the camera in games.", 9, Theme.Muted), M + 34, y, W - 34, 22);
            y += 36;
            var force = Place(dialog, new Check("Force click: press harder after clicking"), M, y, W, 28);
            y += 40;
            Place(dialog, new Caption("Force click pressure", 10, Theme.Muted), M + 34, y, W - 34, 22);
            y += 26;
            var pressure = Place(dialog, new Segmented(TrackpadGestures.Pressures), M + 34, y, W - 34, 38);
            y += 50;
            Place(dialog, new Caption("Force click does", 10, Theme.Muted), M + 34, y, W - 34, 22);
            y += 26;
            var action = Place(dialog, Dark.Combo(TrackpadGestures.Actions), M + 34, y, 260, 32);
            y += 44;
            var haptic = Place(dialog, new Check("Feel a deeper click (haptic feedback)"), M + 34, y, W - 34, 28);

            enabled.Checked = TrackpadGestures.Enabled;
            secondary.Checked = TrackpadGestures.SecondaryClick;
            force.Checked = TrackpadGestures.ForceClick;
            pressure.SelectedIndex = TrackpadGestures.ForcePressure;
            action.SelectedIndex = TrackpadGestures.ForceAction;
            haptic.Checked = TrackpadGestures.ForceHaptic;
            Action sync = delegate
            {
                secondary.Enabled = force.Enabled = enabled.Checked;
                pressure.Enabled = action.Enabled = haptic.Enabled = enabled.Checked && force.Checked;
            };
            sync();
            enabled.CheckedChanged += delegate { TrackpadGestures.Enabled = enabled.Checked; sync(); };
            secondary.CheckedChanged += delegate { TrackpadGestures.SecondaryClick = secondary.Checked; };
            force.CheckedChanged += delegate { TrackpadGestures.ForceClick = force.Checked; sync(); };
            pressure.SelectedChanged += delegate { TrackpadGestures.ForcePressure = pressure.SelectedIndex; };
            action.SelectedIndexChanged += delegate { TrackpadGestures.ForceAction = action.SelectedIndex; };
            haptic.CheckedChanged += delegate { TrackpadGestures.ForceHaptic = haptic.Checked; if (haptic.Checked) TrackpadGestures.Pulse(0x0F); };

            var close = Place(dialog, new FlatButton("", "Close"), M + W - 120, y + 54, 120, 34);
            close.Click += delegate { dialog.Close(); };
            dialog.ShowDialog(owner);
        }
    }
}
