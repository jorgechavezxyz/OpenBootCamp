using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.CoreAudioApi;
using NAudio.Wave;

internal sealed class SpeakerReport
{
    internal string Endpoint;
    internal string Summary;
    internal bool Stereo;
}

internal static class AppleSpeakerTest
{
    private static readonly PropertyKey FormFactor =
        new PropertyKey(new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);

    internal static SpeakerReport Inspect()
    {
        using (var enumerator = new MMDeviceEnumerator())
        {
            var report = new SpeakerReport();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (device)
                {
                    if (!IsAppleSpeaker(device))
                        continue;

                    WaveFormat format;
                    using (var client = device.AudioClient) format = client.MixFormat;
                    report.Endpoint = device.ID;
                    report.Stereo = format.Channels == 2;
                    report.Summary = device.FriendlyName + Environment.NewLine
                        + format.Channels + " channels · " + format.SampleRate.ToString("N0") + " Hz · "
                        + format.BitsPerSample + "-bit mix · "
                        + (device.AudioEndpointVolume.Mute ? "Muted" : device.AudioEndpointVolume.MasterVolumeLevelScalar.ToString("P0") + " volume");
                    break;
                }

            if (report.Endpoint == null)
                report.Summary = "Windows did not expose an active Apple speaker endpoint.";
            report.Summary += Environment.NewLine + Environment.NewLine + "Default output: " + DefaultName(enumerator, DataFlow.Render)
                + Environment.NewLine + "Default input: " + DefaultName(enumerator, DataFlow.Capture);
            return report;
        }
    }

    private static bool IsAppleSpeaker(MMDevice device)
    {
        if (!String.Equals(device.DeviceFriendlyName, "Apple Audio Device", StringComparison.OrdinalIgnoreCase))
            return false;

        var form = device.Properties[FormFactor];
        return form != null && form.Value != null && Convert.ToInt32(form.Value) == 1;
    }

    private static string DefaultName(MMDeviceEnumerator enumerator, DataFlow direction)
    {
        try
        {
            using (MMDevice device = enumerator.GetDefaultAudioEndpoint(direction, Role.Multimedia))
                return device.FriendlyName;
        }
        catch (COMException ex)
        {
            if (ex.ErrorCode != unchecked((int)0x80070490))
                throw;
            return "Unavailable";
        }
    }

    internal static byte[] Tone(int sampleRate, int channel)
    {
        if (channel < 0 || channel > 1 || sampleRate < 8000 || sampleRate > 192000)
            throw new ArgumentOutOfRangeException("channel", "The speaker channel or sample rate is unsupported.");

        int frames = sampleRate * 45 / 100;
        var samples = new float[frames * 2];
        int fade = Math.Max(1, sampleRate / 40);
        for (int frame = 0; frame < frames; frame++)
        {
            double envelope = Math.Min(1, Math.Min(frame, frames - 1 - frame) / (double)fade);
            samples[frame * 2 + channel] = (float)(0.022 * envelope * Math.Sin(2 * Math.PI * 550 * frame / sampleRate));
        }
        var bytes = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    internal static void Play(string endpoint, int channel)
    {
        using (var enumerator = new MMDeviceEnumerator())
        using (MMDevice device = enumerator.GetDevice(endpoint))
        {
            if (device.State != DeviceState.Active || !IsAppleSpeaker(device))
                throw new IOException("The Apple speaker endpoint is unavailable.");
            if (device.AudioEndpointVolume.Mute)
                throw new IOException("The Apple speaker endpoint is muted in Windows.");

            WaveFormat mix;
            using (var client = device.AudioClient) mix = client.MixFormat;
            if (mix.Channels != 2)
                throw new IOException("The channel test requires the Apple speakers to use a stereo mix format.");

            byte[] tone = Tone(mix.SampleRate, channel);
            using (var signal = new ManualResetEventSlim())
            using (var stream = new RawSourceWaveStream(tone, 0, tone.Length, WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, 2)))
            using (var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 50))
            {
                Exception failure = null;
                output.PlaybackStopped += delegate(object sender, StoppedEventArgs e)
                {
                    failure = e.Exception;
                    signal.Set();
                };
                output.Init(stream);
                output.Play();
                if (!signal.Wait(4500))
                {
                    output.Stop();
                    throw new TimeoutException("Windows did not confirm completion of the speaker test.");
                }
                if (failure != null)
                    throw new IOException("Windows could not play the test tone.", failure);
            }
        }
    }
}

internal sealed partial class ControlPanel
{
    private void ShowAudioTools()
    {
        using (var dialog = new Form
        {
            Text = "Audio", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(475, 260),
            AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            Font = Font, BackColor = Background, ForeColor = ForeColor
        })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(13) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dialog.Controls.Add(layout);
            var summary = LabelFor("Reading Windows audio endpoints…", 10, Color.WhiteSmoke);
            var status = LabelFor("", 10, Muted);
            AddRow(layout, summary, 120);

            var row = ButtonRow();
            var left = Action("Test left");
            var right = Action("Test right");
            var settings = Action("Sound settings");
            row.Controls.Add(left);
            row.Controls.Add(right);
            row.Controls.Add(settings);
            AddRow(layout, row, 50);
            AddRow(layout, status, 53);
            left.Enabled = right.Enabled = false;
            SpeakerReport report = null;

            dialog.Shown += async delegate
            {
                try
                {
                    report = await Task.Run((Func<SpeakerReport>)AppleSpeakerTest.Inspect);
                    if (!dialog.IsDisposed)
                    {
                        summary.Text = report.Summary;
                        left.Enabled = right.Enabled = report.Stereo;
                    }
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                        summary.Text = ex.Message;
                }
            };
            Func<int, Task> play = async channel =>
            {
                left.Enabled = right.Enabled = false;
                string side = channel == 0 ? "left" : "right";
                status.Text = "Playing " + side + " channel…";
                try
                {
                    await Task.Run(() => AppleSpeakerTest.Play(report.Endpoint, channel));
                    if (!dialog.IsDisposed)
                        status.Text = "Windows completed the test. Listen for the " + side + " speaker.";
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                        status.Text = ex.Message;
                }
                finally
                {
                    if (!dialog.IsDisposed)
                        left.Enabled = right.Enabled = report.Stereo;
                }
            };
            left.Click += async delegate { await play(0); };
            right.Click += async delegate { await play(1); };
            settings.Click += delegate
            {
                try { using (Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception ex) { status.Text = ex.Message; }
            };
            Theme.ShowLegacy(dialog, this);
        }
    }
}
