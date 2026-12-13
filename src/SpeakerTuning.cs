using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Mac speaker tuning on Windows: the per-model speaker DSP from the KAIT2EN project
// (https://github.com/kaiT2en/KaiT2en-Fedora, GPL-3.0-or-later, (C) André Eikmeyer), which
// reproduces what macOS applies to each Mac's speakers, converted into an Equalizer APO config.
// Nothing of it ships with openbootcamp: the profile is downloaded from a pinned KAIT2EN commit,
// checked against a pinned SHA-256 and converted on this PC. The converted config says it is
// based on KAIT2EN and keeps the notice, as its license asks.
//
// Windows gives the speakers one stereo endpoint (Apple's driver splits woofers and tweeters), so
// the stereo stage is ported: the EQ chain before the crossover (raw biquads, 48 kHz) and the
// crosstalk cancellation (mid delay + side FIR). Virtual bass, compressors, limiters and the
// per-driver crossover EQ have no Equalizer APO equivalent and are left out; a preamp keeps the
// EQ's peak below full scale instead of the limiter.
internal static class SpeakerTuning
{
    internal const string Commit = "1a4aa1c14ac179f43d55f5c8bbe926db051066f5";
    private const string Base = "https://raw.githubusercontent.com/kaiT2en/KaiT2en-Fedora/" + Commit + "/dsp/profiles/";
    private const int Rate = 48000;

    // Mac model -> KAIT2EN profile, SHA-256 of graph.json, SHA-256 of XTC-side-48k.wav (null: none).
    private static readonly Dictionary<string, string[]> Profiles = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        { "MacBookPro15,1", new[] { "15_1", "2733367c250beca4ea37e6cbdb560d87d85d0cbffe43cc68838583940803cb89", null } },
        { "MacBookPro15,2", new[] { "15_2", "226e2015e1b3abd707a21ca6b3276f6715a8d70897e177a22c989ac97cd95f1b", "65da9138eba1a65c7859345c01b4f25aff37c16ad905a0395f338b91935d2ef7" } },
        { "MacBookPro15,3", new[] { "15_3", "37661878920ae84d67dcecac1c31daee7b1339be302a28b84730bee1e2785911", null } },
        { "MacBookPro15,4", new[] { "15_4", "76663eb4215a390d535c28b7390d719891f2e0ad757732533f3d031854f8466a", "59f929c3eafc5a4ec0660f06abb2e5b5c80c73fabbb56c71b2c1759142dc4522" } },
        { "MacBookPro16,1", new[] { "16_1", "a93739ade2d9c02da3cd439dee3b14605a117ac5b383fad95017494464fe390d", "bf995c5c45da16caabdab310d2949c2078705593cd97b388e1db68de2885da84" } },
        { "MacBookPro16,2", new[] { "16_2", "70dc6e70634f19cdf8947608fb9dd4320dd7648314f34b8cf6010f6a0bbe2979", "5870ce5e8ac72d472ab8b16e106e95f696b63cceb3b943acc102e86339dbef79" } },
        { "MacBookPro16,3", new[] { "16_3", "ec619820152068181f10067b109df4d85f5d8cc708ecbd58ddaad10f66c43baa", "d5ccbd1a10b199a969cbddf33ef18fc02579d4c69d18f74be4ac93e7993c5045" } },
        { "MacBookPro16,4", new[] { "16_4", "3ea8fff7547fb3c3702406904dbd87a098199e4571ba254ee2806409979c87bf", "bf995c5c45da16caabdab310d2949c2078705593cd97b388e1db68de2885da84" } },
        { "MacBookAir8,1", new[] { "8_1", "448c8c72f14f0f39804cfa9b4ac8512694e0329c84eeb0971072269573bd29fb", "8c6a5b8112dfc21b897a7244436eaedc3c7d14a8fdeb32e7f99373fbeeb0c654" } },
        { "MacBookAir8,2", new[] { "8_2", "4078f574c0d10ab96217d7bc25b79a136ce6644c27ea3ac91bc4a61c33cf981f", "8c6a5b8112dfc21b897a7244436eaedc3c7d14a8fdeb32e7f99373fbeeb0c654" } },
        { "MacBookAir9,1", new[] { "9_1", "44bb2b2961e1895276bf6ddda9ac5f062ad8965290a578b0eee44b31270e5b0f", "ab1dda87d6ab0875f64d9dce5d516fc0ad11978795dedb7d6efb5347066af841" } },
        { "iMac20,1", new[] { "imac20_1", "8d75e859f624af619e55d8d7e1d6356560932f0a6e9b1000138df3e51e255608", null } },
        { "iMacPro1,1", new[] { "imacpro1_1", "28376a4fc1909465c0e44eccb40a9694ac32dd848e6445112748edd586d5a9bb", null } },
    };

    internal static bool Supported(string model) { return model != null && Profiles.ContainsKey(model); }

    // Downloads, verifies and converts the profile for this Mac into folder (config text and the
    // side FIR). Returns the config file's name.
    internal static string Prepare(string model, string folder)
    {
        string[] p;
        if (!Profiles.TryGetValue(model, out p)) throw new NotSupportedException("No speaker profile for " + model + ".");
        byte[] graph = CoolingSetup.DownloadPinned(Base + p[0] + "/graph.json", "kait2en-" + p[0] + "-graph.json", p[1].ToUpperInvariant(), "speaker profile");
        string fir = null;
        if (p[2] != null)
        {
            byte[] wav = CoolingSetup.DownloadPinned(Base + p[0] + "/XTC-side-48k.wav", "kait2en-" + p[0] + "-XTC-side-48k.wav", p[2].ToUpperInvariant(), "speaker crosstalk filter");
            fir = "openbootcamp-speakers-" + p[0] + "-side.wav";
            File.WriteAllBytes(Path.Combine(folder, fir), wav);
        }
        string config = Convert(Encoding.UTF8.GetString(graph), model, fir);
        const string name = "openbootcamp-speakers.txt";
        File.WriteAllText(Path.Combine(folder, name), config, new UTF8Encoding(false));
        return name;
    }

    private sealed class Biquad { internal double B0, B1, B2, A0, A1, A2; }

    internal static string Convert(string json, string model, string sideFir)
    {
        var root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.DeserializeObject(json);
        var graph = (Dictionary<string, object>)root["filter.graph"];
        var nodes = ((object[])graph["nodes"]).Cast<Dictionary<string, object>>().ToList();
        bool stereoOut = ((object[])graph["outputs"]).Length == 2;
        // Tone<stage>_c<channel>_f<filter>_<part>: stereo stages only (Tone3 is per driver on Macs
        // with a crossover: more than 2 outputs).
        var name = new Regex(@"^Tone(\d+)_c([01])_f(\d+)_(\d+)$");
        var filters = new[] { new List<Tuple<int, int, int, Biquad>>(), new List<Tuple<int, int, int, Biquad>>() };
        foreach (var n in nodes)
        {
            object label; if (!n.TryGetValue("label", out label) || (string)label != "bq_raw") continue;
            Match m = name.Match((string)n["name"]);
            if (!m.Success) continue;
            int stage = int.Parse(m.Groups[1].Value);
            if (stage >= 3 && !stereoOut) continue;
            var config = (Dictionary<string, object>)n["config"];
            foreach (Dictionary<string, object> c in (object[])config["coefficients"])
                if (System.Convert.ToInt32(c["rate"]) == Rate)
                    filters[int.Parse(m.Groups[2].Value)].Add(Tuple.Create(stage, int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), new Biquad
                    {
                        B0 = D(c["b0"]), B1 = D(c["b1"]), B2 = D(c["b2"]), A0 = D(c["a0"]), A1 = D(c["a1"]), A2 = D(c["a2"])
                    }));
        }
        for (int ch = 0; ch < 2; ch++) filters[ch].Sort((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2 != b.Item2 ? a.Item2.CompareTo(b.Item2) : a.Item3.CompareTo(b.Item3));
        double delay = 0;
        foreach (var n in nodes)
            if ((string)n["name"] == "XTC_mid_delay")
                delay = D(((Dictionary<string, object>)n["control"])["Delay (s)"]);

        double peak = Math.Max(PeakDb(filters[0].Select(t => t.Item4)), PeakDb(filters[1].Select(t => t.Item4)));
        var s = new StringBuilder();
        s.AppendLine("# Mac speaker tuning for " + model + ", generated by openbootcamp.");
        s.AppendLine("# Based on KAIT2EN (https://github.com/kaiT2en/KaiT2en-Fedora, commit " + Commit + "),");
        s.AppendLine("# Copyright (C) 2026 André Eikmeyer, GPL-3.0-or-later with additional terms.");
        s.AppendLine("# Modified: stereo stage only, converted to Equalizer APO; virtual bass, compressors and limiters omitted.");
        s.AppendLine(F("Preamp: {0} dB", -Math.Max(0, peak) - 1));
        for (int ch = 0; ch < 2; ch++)
        {
            s.AppendLine(ch == 0 ? "Channel: L" : "Channel: R");
            foreach (var f in filters[ch].Where(t => t.Item1 <= 2)) Line(s, f.Item4);
        }
        if (sideFir != null)
        {
            s.AppendLine("Channel: all");
            s.AppendLine("Copy: M=0.5*L+0.5*R S=0.5*L+-0.5*R");
            s.AppendLine("Channel: M");
            s.AppendLine(F("Delay: {0} ms", delay * 1000));
            s.AppendLine("Channel: S");
            s.AppendLine("Convolution: " + sideFir);
            s.AppendLine("Copy: L=M+S R=M+-1*S");
        }
        if (stereoOut)
            for (int ch = 0; ch < 2; ch++)
            {
                var late = filters[ch].Where(t => t.Item1 >= 3).ToList();
                if (late.Count == 0) continue;
                s.AppendLine(ch == 0 ? "Channel: L" : "Channel: R");
                foreach (var f in late) Line(s, f.Item4);
            }
        s.AppendLine("Channel: all");
        return s.ToString();
    }

    private static void Line(StringBuilder s, Biquad b)
    {
        s.AppendLine(F("Filter: ON IIR Order 2 Coefficients {0} {1} {2} {3} {4} {5}", b.B0, b.B1, b.B2, b.A0, b.A1, b.A2));
    }

    // Highest gain of the chain over 20 Hz - 20 kHz.
    private static double PeakDb(IEnumerable<Biquad> chain)
    {
        var list = chain.ToList();
        double peak = double.MinValue;
        for (double f = 20; f <= 20000; f *= 1.01)
        {
            double w = 2 * Math.PI * f / Rate, db = 0;
            foreach (var b in list)
            {
                double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
                double nr = b.B0 + b.B1 * c1 + b.B2 * c2, ni = -(b.B1 * s1 + b.B2 * s2);
                double dr = b.A0 + b.A1 * c1 + b.A2 * c2, di = -(b.A1 * s1 + b.A2 * s2);
                db += 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
            }
            peak = Math.Max(peak, db);
        }
        return list.Count == 0 ? 0 : peak;
    }

    private static double D(object o) { return System.Convert.ToDouble(o, CultureInfo.InvariantCulture); }
    private static string F(string format, params object[] args) { return string.Format(CultureInfo.InvariantCulture, format, args.Select(a => a is double ? ((double)a).ToString("R", CultureInfo.InvariantCulture) : a).ToArray()); }
}
