using NAudio.MediaFoundation;
using NAudio.Wave;
using Souvenir.Services;

namespace PeqTests;

internal static class Program
{
    private static int _failures;

    private static void Check(bool condition, string message)
    {
        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {message}");
        if (!condition) _failures++;
    }

    private static void CheckNear(double actual, double expected, double tolerance, string message) =>
        Check(Math.Abs(actual - expected) <= tolerance, $"{message}: got {actual:0.000}, expected {expected:0.000} ± {tolerance}");

    private static int Main()
    {
        try
        {
            MediaFoundationApi.Startup();
        }
        catch
        {
            // tests that need Media Foundation will report their own error
        }

        ResponseTests();
        ProcessorTests();
        RendererTests();
        FadeTests();

        Console.WriteLine(_failures == 0 ? "ALL PASS" : $"{_failures} FAILURE(S)");
        return _failures == 0 ? 0 : 1;
    }

    private static void ResponseTests()
    {
        Console.WriteLine("frequency response");

        var settings = PeqSettings.CreateDefault();
        settings.Bands[0] = new PeqBand { Type = PeqFilterType.Peak, Frequency = 1000, GainDb = 6, Q = 2 };

        CheckNear(PeqResponse.Db(settings, 1000, 48000), 6.0, 0.05, "peak +6 dB at 1 kHz");
        CheckNear(PeqResponse.Db(settings, 20, 48000), 0.0, 0.3, "peak has no effect at 20 Hz");
        CheckNear(PeqResponse.Db(settings, 20000, 48000), 0.0, 0.3, "peak has no effect at 20 kHz");
        Check(PeqResponse.Db(settings, 1414, 48000) is > 2 and < 6, "skirt at 1.41 kHz lies between 2 and 6 dB");

        settings.Enabled = false;
        CheckNear(PeqResponse.Db(settings, 1000, 48000), 0.0, 1e-9, "bypass gives 0 dB");
        settings.Enabled = true;

        settings.Bands[0] = new PeqBand { Type = PeqFilterType.LowShelf, Frequency = 100, GainDb = 6, Q = 0.707 };
        CheckNear(PeqResponse.Db(settings, 20, 48000), 6.0, 0.1, "low shelf +6 dB deep in the low end");
        CheckNear(PeqResponse.Db(settings, 10000, 48000), 0.0, 0.1, "low shelf untouched at 10 kHz");

        settings.Bands[0] = new PeqBand { Type = PeqFilterType.HighShelf, Frequency = 8000, GainDb = -6, Q = 0.707 };
        CheckNear(PeqResponse.Db(settings, 16000, 48000), -6.0, 0.1, "high shelf -6 dB at 16 kHz");
        CheckNear(PeqResponse.Db(settings, 100, 48000), 0.0, 0.1, "high shelf untouched at 100 Hz");

        var cascade = PeqSettings.CreateDefault();
        cascade.Bands[0] = new PeqBand { Frequency = 1000, GainDb = 6, Q = 2 };
        cascade.Bands[1] = new PeqBand { Frequency = 1000, GainDb = 6, Q = 2 };
        CheckNear(PeqResponse.Db(cascade, 1000, 48000), 12.0, 0.1, "two identical peaks cascade to +12 dB");

        var flat = PeqSettings.CreateDefault();
        CheckNear(PeqResponse.Db(flat, 1000, 48000), 0.0, 1e-9, "default (flat) preset is neutral");
    }

    private static void ProcessorTests()
    {
        Console.WriteLine("sample processing");

        const int sampleRate = 48000;
        const double amplitude = 0.25;

        var settings = PeqSettings.CreateDefault();
        settings.Bands[0] = new PeqBand { Frequency = 1000, GainDb = 6, Q = 2 };

        double rmsIn = MeasureRms(new SineWaveProvider(sampleRate, 1, 1000, amplitude), 0.1, 0.35);
        double rmsOut = MeasureRms(new SineWaveProvider(sampleRate, 1, 1000, amplitude), settings, 0.1, 0.35);

        double gainDb = 20 * Math.Log10(rmsOut / rmsIn);
        CheckNear(gainDb, 6.0, 0.25, "processed 1 kHz sine gains ~6 dB");

        var bypass = settings.Clone();
        bypass.Enabled = false;
        double rmsBypass = MeasureRms(new PeqProcessor(new SineWaveProvider(sampleRate, 1, 1000, amplitude)), bypass, 0.1, 0.35);
        CheckNear(rmsBypass / rmsIn, 1.0, 0.001, "disabled EQ passes the signal through unchanged");

        double rmsOffBand = MeasureRms(new PeqProcessor(new SineWaveProvider(sampleRate, 1, 100, amplitude)), settings, 0.1, 0.35);
        double rmsOffBandIn = MeasureRms(new SineWaveProvider(sampleRate, 1, 100, amplitude), 0.1, 0.35);
        CheckNear(20 * Math.Log10(rmsOffBand / rmsOffBandIn), 0.0, 0.05, "far-off-frequency sine stays flat");

        // stereo: both channels must be processed independently
        var stereoIn = new SineWaveProvider(sampleRate, 2, 1000, amplitude);
        double rmsStereoIn = MeasureRms(stereoIn, 0.1, 0.2);
        double rmsStereoOut = MeasureRms(new PeqProcessor(new SineWaveProvider(sampleRate, 2, 1000, amplitude)), settings, 0.1, 0.2);
        CheckNear(20 * Math.Log10(rmsStereoOut / rmsStereoIn), 6.0, 0.25, "stereo signal is boosted on both channels");

        // live coefficient update must not crash and must take effect
        var processor = new PeqProcessor(new SineWaveProvider(sampleRate, 1, 1000, amplitude));
        processor.Update(settings);
        var sink = new float[4800];
        processor.Read(sink, 0, sink.Length);
        var other = settings.Clone();
        other.Bands[0].GainDb = -6;
        processor.Update(other);
        double rmsAfterUpdate = MeasureRms(processor, null, 0.1, 0.2);
        CheckNear(20 * Math.Log10(rmsAfterUpdate / rmsIn), -6.0, 0.4, "live update changes the gain without restarting");
    }

    private static void FadeTests()
    {
        Console.WriteLine("audio fade");

        Check(AudioFade.FadeFrameCount(48000, 480000, 1.0) == 48000, "one-second fade uses 48000 frames at 48 kHz");
        Check(AudioFade.FadeFrameCount(48000, 144000, 1.0) == 48000, "a 3 s clip has room for 1 s fades at both ends");
        Check(AudioFade.FadeFrameCount(1000, 3000, 2.0) == 1500, "fades clamp to half the clip when they would overlap");
        Check(AudioFade.FadeFrameCount(48000, 480000, 0) == 0, "zero fade duration leaves the clip untouched");

        const int rate = 1000;
        const int totalFrames = 4000;
        var faded = new FadeSampleProvider(new ConstantSampleProvider(rate, 2, 0.5f), totalFrames, 1.0);
        var output = ReadAll(faded);
        Check(output.Count == totalFrames * 2, "fade keeps the requested sample count");
        CheckNear(Math.Abs(output[0]), 0, 1e-6, "first sample is silent");
        CheckNear(Math.Abs(output[^1]), 0, 1e-6, "last sample is silent");
        CheckNear(Math.Abs(output[2 * 500]), 0.25, 0.01, "halfway through the fade-in is at half gain");
        CheckNear(Math.Abs(output[2 * 2000]), 0.5, 1e-6, "middle of the clip is untouched");
        CheckNear(Math.Abs(output[2 * (totalFrames - 1 - 500)]), 0.25, 0.01, "halfway through the fade-out is at half gain");

        string dir = Path.Combine(Path.GetTempPath(), "souvenir-fade-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            string input = Path.Combine(dir, "input.wav");
            long samples = 48000L * 2 * 2; // 2 s, stereo
            WaveFileWriter.CreateWaveFile16(
                input,
                new LengthLimitedSampleProvider(new ConstantSampleProvider(48000, 2, 0.25f), samples));

            string wav = Path.Combine(dir, "faded.wav");
            PeqRenderer.RenderSegment(input, TimeSpan.Zero, TimeSpan.FromSeconds(2), null, wav, 0.5);
            using var reader = new WaveFileReader(wav);
            var data = ReadAll(reader.ToSampleProvider().ToMono());
            Check(data.Count == 96000, "fade-only renderer returns the full 2 s segment");
            CheckNear(Math.Abs(data[0]), 0, 1e-4, "renderer starts from silence");
            CheckNear(Math.Abs(data[^1]), 0, 1e-4, "renderer ends in silence");
            CheckNear(data[12000], 0.125, 0.01, "renderer reaches half gain halfway through fade-in");
            CheckNear(data[48000], 0.25, 0.001, "renderer leaves the middle untouched");
            CheckNear(data[96000 - 1 - 12000], 0.125, 0.01, "renderer reaches half gain halfway through fade-out");

            using var source = new LosslessAudioSource(input, TimeSpan.Zero, TimeSpan.FromSeconds(2), null, 0.5);
            var sourceData = ReadAll(source.Provider);
            Check(sourceData.Count == source.TotalFrames * source.Channels, "lossless source caps faded output at the requested frames");
            CheckNear(Math.Abs(sourceData[0]), 0, 1e-4, "lossless source starts from silence");
            CheckNear(Math.Abs(sourceData[^1]), 0, 1e-4, "lossless source ends in silence");
            CheckNear(sourceData[48000], 0.25, 0.001, "lossless source leaves the middle untouched");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void RendererTests()
    {
        Console.WriteLine("offline renderer");

        string dir = Path.Combine(Path.GetTempPath(), "souvenir-peq-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            string input = Path.Combine(dir, "input.wav");
            long inputSamples = 48000L * 2 * 2; // 2 seconds, stereo
            WaveFileWriter.CreateWaveFile16(input, new LengthLimitedSampleProvider(new SineWaveProvider(48000, 2, 1000, 0.25), inputSamples));

            var settings = PeqSettings.CreateDefault();
            settings.Bands[0] = new PeqBand { Frequency = 1000, GainDb = 6, Q = 2 };

            string output = Path.Combine(dir, "filtered.wav");
            PeqRenderer.RenderSegment(input, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5), settings, output);

            using var reader = new WaveFileReader(output);
            CheckNear(reader.TotalTime.TotalSeconds, 1.0, 0.02, "rendered segment length matches 0.5–1.5 s");

            var samples = reader.ToSampleProvider().ToMono();
            var buffer = new List<float>();
            var temp = new float[4096];
            int read;
            while ((read = samples.Read(temp, 0, temp.Length)) > 0)
            {
                for (int i = 0; i < read; i++) buffer.Add(temp[i]);
            }

            int skip = (int)(48000 * 0.1);
            double sum = 0;
            for (int i = skip; i < buffer.Count; i++) sum += buffer[i] * buffer[i];
            double rms = Math.Sqrt(sum / Math.Max(1, buffer.Count - skip));
            double expected = 0.25 / Math.Sqrt(2) * Math.Pow(10, 6.0 / 20);
            CheckNear(rms / expected, 1.0, 0.05, "filtered segment carries +6 dB at 1 kHz");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>RMS over [startSeconds, startSeconds+lengthSeconds) of a source, optionally through PEQ.</summary>
    private static double MeasureRms(ISampleProvider source, double startSeconds, double lengthSeconds) =>
        MeasureRms(source, null, startSeconds, lengthSeconds);

    private static List<float> ReadAll(ISampleProvider provider)
    {
        var output = new List<float>();
        var buffer = new float[4096];
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < read; i++) output.Add(buffer[i]);
        }
        return output;
    }

    private static double MeasureRms(ISampleProvider source, PeqSettings? settings, double startSeconds, double lengthSeconds)
    {
        ISampleProvider provider = source;
        if (settings != null)
        {
            var peq = new PeqProcessor(source);
            peq.Update(settings);
            provider = peq;
        }

        int channels = provider.WaveFormat.Channels;
        int sampleRate = provider.WaveFormat.SampleRate;
        int skip = (int)(sampleRate * startSeconds) * channels;
        int take = (int)(sampleRate * lengthSeconds) * channels;
        int total = skip + take;

        var buffer = new float[4096];
        double sum = 0;
        int processed = 0;
        int consumedForMeasure = 0;

        while (processed < total)
        {
            int want = Math.Min(buffer.Length, total - processed);
            int read = provider.Read(buffer, 0, want);
            if (read <= 0) break;

            for (int i = 0; i < read; i++)
            {
                int index = processed + i;
                if (index >= skip)
                {
                    sum += buffer[i] * buffer[i];
                    consumedForMeasure++;
                }
            }

            processed += read;
        }

        return Math.Sqrt(sum / Math.Max(1, consumedForMeasure));
    }

    private sealed class SineWaveProvider : ISampleProvider
    {
        private readonly WaveFormat _format;
        private readonly double _frequency;
        private readonly double _amplitude;
        private double _phase;

        public SineWaveProvider(int sampleRate, int channels, double frequency, double amplitude)
        {
            _format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _frequency = frequency;
            _amplitude = amplitude;
        }

        public WaveFormat WaveFormat => _format;

        public int Read(float[] buffer, int offset, int count)
        {
            int channels = _format.Channels;
            for (int i = 0; i < count; i += channels)
            {
                float value = (float)(Math.Sin(_phase) * _amplitude);
                for (int c = 0; c < channels && i + c < count; c++) buffer[offset + i + c] = value;
                _phase += 2 * Math.PI * _frequency / _format.SampleRate;
                if (_phase > Math.PI * 2) _phase -= Math.PI * 2;
            }
            return count;
        }
    }

    private sealed class ConstantSampleProvider : ISampleProvider
    {
        private readonly WaveFormat _format;
        private readonly float _value;

        public ConstantSampleProvider(int sampleRate, int channels, float value)
        {
            _format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _value = value;
        }

        public WaveFormat WaveFormat => _format;

        public int Read(float[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++) buffer[offset + i] = _value;
            return count;
        }
    }
}
