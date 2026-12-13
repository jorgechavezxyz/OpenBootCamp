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
        using (Form dialog = Theme.NewWindow("openbootcamp — Audio", 480, 400))
        {
            const int M = 20, W = 440, I = 34;
            Place(dialog, new Header("\uE767", "Audio"), M, 16, W, 30);
            int y = 60;
            var summary = Place(dialog, new Caption("Reading Windows audio devices…", 10), M, y, W, 92);
            y += 100;
            var left = Place(dialog, new FlatButton("\uE995", "Test left"), M, y, 136, 36);
            var right = Place(dialog, new FlatButton("\uE995", "Test right"), M + 146, y, 136, 36);
            var settings = Place(dialog, new FlatButton("\uE713", "Sound settings"), M + 292, y, W - 292, 36);
            y += 52;

            Place(dialog, new Caption("Speaker tuning", 10, Theme.Muted), M, y, W, 22);
            y += 28;
            string model = MacModels.Identifier();
            bool supported = SpeakerTuning.Supported(model);
            var tuning = Place(dialog, new Check("Mac speaker tuning"), M, y, W, 28);
            y += 28;
            var tuningNote = Place(dialog, new Caption(supported
                ? "The macOS speaker EQ for this Mac, from the KAIT2EN project, via Equalizer APO."
                : "No speaker profile for this Mac yet.", 9, Theme.Muted), M + I, y, W - I, 40);
            y += 48;
            var status = Place(dialog, new Caption("", 9, Theme.Muted), M, y, W - 130, 40);
            var done = Place(dialog, new FlatButton(null, "Done", true), M + W - 120, y, 120, 36);
            done.Click += delegate { dialog.Close(); };
            dialog.ClientSize = new Size(480, y + 56);

            left.Enabled = right.Enabled = false;
            bool busy = false;
            tuning.Enabled = supported && !preview;
            tuning.Checked = supported && SpeakerSetup.Active;
            tuning.CheckedChanged += async delegate
            {
                if (busy) return;
                bool on = tuning.Checked;
                busy = true; tuning.Enabled = false;
                status.Text = on ? "Downloading and setting up speaker tuning…" : "Removing speaker tuning…";
                try
                {
                    int code = await Task.Run(() =>
                    {
                        try { File.Delete(Path.Combine(Path.GetTempPath(), "openbootcamp-speakers-error.txt")); } catch (Exception) { }
                        using (var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--speaker-setup " + (on ? "on" : "off")) { UseShellExecute = true, Verb = "runas" }))
                        {
                            p.WaitForExit();
                            return p.ExitCode;
                        }
                    });
                    bool active = SpeakerSetup.Active;
                    if (dialog.IsDisposed) return;
                    status.Text = code == 0 && active == on ? (on ? "Speaker tuning is on." : "Speaker tuning is off.")
                        : "Setup failed" + ElevatedError() + ".";
                    tuning.Checked = active;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    if (!dialog.IsDisposed) { status.Text = "Cancelled."; tuning.Checked = !on; }
                }
                finally
                {
                    busy = false;
                    if (!dialog.IsDisposed) tuning.Enabled = true;
                }
            };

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
                    if (!dialog.IsDisposed) summary.Text = ex.Message;
                }
            };
            Func<int, Task> play = async channel =>
            {
                left.Enabled = right.Enabled = false;
                string side = channel == 0 ? "left" : "right";
                status.Text = "Playing the " + side + " channel…";
                try
                {
                    await Task.Run(() => AppleSpeakerTest.Play(report.Endpoint, channel));
                    if (!dialog.IsDisposed) status.Text = "Listen for the " + side + " speaker.";
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed) status.Text = ex.Message;
                }
                finally
                {
                    if (!dialog.IsDisposed) left.Enabled = right.Enabled = report.Stereo;
                }
            };
            left.Click += async delegate { await play(0); };
            right.Click += async delegate { await play(1); };
            settings.Click += delegate
            {
                try { using (Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception ex) { status.Text = ex.Message; }
            };
            Theme.ShowScaled(dialog, this);
        }
    }

    private static string ElevatedError()
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "openbootcamp-speakers-error.txt");
            if (!File.Exists(path)) return "";
            string text = File.ReadAllText(path).Trim();
            File.Delete(path);
            return text.Length == 0 ? "" : ": " + text.TrimEnd('.');
        }
        catch (Exception) { return ""; }
    }
}
