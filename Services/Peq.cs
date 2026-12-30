using System.Text.Json;
using System.Text.Json.Serialization;
using NAudio.Wave;

namespace Souvenir.Services;

/// <summary>Kind of RBJ biquad used by a band.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PeqFilterType
{
    Peak,
    LowShelf,
    HighShelf,
}

public sealed class PeqBand
{
    public bool Enabled { get; set; } = true;
    public PeqFilterType Type { get; set; } = PeqFilterType.Peak;
    public double Frequency { get; set; } = 1000;
    public double GainDb { get; set; }
    public double Q { get; set; } = 1.0;
}

/// <summary>Six-band parametric equalizer settings (persisted as JSON).</summary>
public sealed class PeqSettings
{
    public const int BandCount = 6;
    public const double MinGainDb = -12;
    public const double MaxGainDb = 12;
    public const double MinFrequency = 20;
    public const double MaxFrequency = 20000;
    public const double MinQ = 0.3;
    public const double MaxQ = 6;

    public bool Enabled { get; set; } = true;

    public List<PeqBand> Bands { get; set; } = CreateDefaultBands();

    public static List<PeqBand> CreateDefaultBands() => new()
    {
        new() { Frequency = 80, Q = 1.0 },
        new() { Frequency = 250, Q = 1.0 },
        new() { Frequency = 800, Q = 1.0 },
        new() { Frequency = 2500, Q = 1.0 },
        new() { Frequency = 6000, Q = 1.0 },
        new() { Frequency = 12000, Q = 1.0 },
    };

    public static PeqSettings CreateDefault() => new();

    /// <summary>True when the equalizer would actually change the sound.</summary>
    public bool HasActiveGain =>
        Enabled && Bands.Any(b => b.Enabled && Math.Abs(b.GainDb) >= 0.05);

    public void ResetBands()
    {
        Bands = CreateDefaultBands();
    }

    /// <summary>Repairs settings loaded from disk (wrong count / out of range values).</summary>
    public void Normalize()
    {
        var defaults = CreateDefaultBands();
        if (Bands == null || Bands.Count != BandCount)
        {
            var fixedBands = new List<PeqBand>(BandCount);
            for (int i = 0; i < BandCount; i++)
            {
                var band = Bands != null && i < Bands.Count ? Bands[i] : null;
                fixedBands.Add(band ?? defaults[i]);
            }
            Bands = fixedBands;
        }

        foreach (var band in Bands)
        {
            band.Frequency = Math.Clamp(band.Frequency, MinFrequency, MaxFrequency);
            band.GainDb = Math.Clamp(band.GainDb, MinGainDb, MaxGainDb);
            band.Q = Math.Clamp(band.Q, MinQ, MaxQ);
            if (!Enum.IsDefined(typeof(PeqFilterType), band.Type)) band.Type = PeqFilterType.Peak;
        }
    }

    public PeqSettings Clone() => new()
    {
        Enabled = Enabled,
        Bands = Bands.Select(b => new PeqBand
        {
            Enabled = b.Enabled,
            Type = b.Type,
            Frequency = b.Frequency,
            GainDb = b.GainDb,
            Q = b.Q,
        }).ToList(),
    };
}

/// <summary>Loads/saves <see cref="PeqSettings"/> in %LOCALAPPDATA%\Souvenir\peq.json.</summary>
public static class PeqStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Souvenir", "peq.json");

    public static PeqSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<PeqSettings>(File.ReadAllText(FilePath), Options);
                if (settings != null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch
        {
            // fall through to defaults on a corrupt/older file
        }

        return PeqSettings.CreateDefault();
    }

    public static void Save(PeqSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // EQ still works for this session even if the file could not be written
        }
    }
}

/// <summary>RBJ cookbook biquad coefficients (normalized so a0 = 1).</summary>
public readonly struct BiquadCoefficients
{
    public double B0 { get; init; }
    public double B1 { get; init; }
    public double B2 { get; init; }
    public double A1 { get; init; }
    public double A2 { get; init; }

    public static BiquadCoefficients Identity => new() { B0 = 1, B1 = 0, B2 = 0, A1 = 0, A2 = 0 };

    public static BiquadCoefficients Create(PeqBand band, double sampleRate)
    {
        if (!band.Enabled || sampleRate <= 0) return Identity;
        if (Math.Abs(band.GainDb) < 0.01) return Identity;

        double f = Math.Clamp(band.Frequency, 10, sampleRate * 0.49);
        double q = Math.Clamp(band.Q, 0.1, 20);
        double gain = Math.Clamp(band.GainDb, -24, 24);

        double amplitude = Math.Pow(10, gain / 40.0);
        double w0 = 2 * Math.PI * f / sampleRate;
        double cos = Math.Cos(w0);
        double sin = Math.Sin(w0);
        double alpha = sin / (2 * q);

        double b0, b1, b2, a0, a1, a2;

        switch (band.Type)
        {
            case PeqFilterType.LowShelf:
            {
                double sqrtA2alpha = 2 * Math.Sqrt(amplitude) * alpha;
                b0 = amplitude * ((amplitude + 1) - (amplitude - 1) * cos + sqrtA2alpha);
                b1 = 2 * amplitude * ((amplitude - 1) - (amplitude + 1) * cos);
                b2 = amplitude * ((amplitude + 1) - (amplitude - 1) * cos - sqrtA2alpha);
                a0 = (amplitude + 1) + (amplitude - 1) * cos + sqrtA2alpha;
                a1 = -2 * ((amplitude - 1) + (amplitude + 1) * cos);
                a2 = (amplitude + 1) + (amplitude - 1) * cos - sqrtA2alpha;
                break;
            }
            case PeqFilterType.HighShelf:
            {
                double sqrtA2alpha = 2 * Math.Sqrt(amplitude) * alpha;
                b0 = amplitude * ((amplitude + 1) + (amplitude - 1) * cos + sqrtA2alpha);
                b1 = -2 * amplitude * ((amplitude - 1) + (amplitude + 1) * cos);
                b2 = amplitude * ((amplitude + 1) + (amplitude - 1) * cos - sqrtA2alpha);
                a0 = (amplitude + 1) - (amplitude - 1) * cos + sqrtA2alpha;
                a1 = 2 * ((amplitude - 1) - (amplitude + 1) * cos);
                a2 = (amplitude + 1) - (amplitude - 1) * cos - sqrtA2alpha;
                break;
            }
            default: // Peaking EQ
            {
                b0 = 1 + alpha * amplitude;
                b1 = -2 * cos;
                b2 = 1 - alpha * amplitude;
                a0 = 1 + alpha / amplitude;
                a1 = -2 * cos;
                a2 = 1 - alpha / amplitude;
                break;
            }
        }

        if (Math.Abs(a0) < 1e-12) return Identity;

        return new BiquadCoefficients
        {
            B0 = b0 / a0,
            B1 = b1 / a0,
            B2 = b2 / a0,
            A1 = a1 / a0,
            A2 = a2 / a0,
        };
    }

    /// <summary>Magnitude response |H(e^jw)| at the given frequency (linear, not dB).</summary>
    public double MagnitudeAt(double frequency, double sampleRate)
    {
        double w = 2 * Math.PI * frequency / sampleRate;
        double cos1 = Math.Cos(w);
        double sin1 = Math.Sin(w);
        double cos2 = Math.Cos(2 * w);
        double sin2 = Math.Sin(2 * w);

        double numRe = B0 + B1 * cos1 + B2 * cos2;
        double numIm = -(B1 * sin1 + B2 * sin2);
        double denRe = 1 + A1 * cos1 + A2 * cos2;
        double denIm = -(A1 * sin1 + A2 * sin2);

        double num = Math.Sqrt(numRe * numRe + numIm * numIm);
        double den = Math.Sqrt(denRe * denRe + denIm * denIm);
        return num / Math.Max(den, 1e-12);
    }
}

/// <summary>Frequency-response helper used by the on-screen curve.</summary>
public static class PeqResponse
{
    /// <summary>Combined response of all enabled bands, in dB.</summary>
    public static double Db(PeqSettings settings, double frequency, double sampleRate)
    {
        if (!settings.Enabled) return 0;

        double linear = 1;
        foreach (var band in settings.Bands)
        {
            if (!band.Enabled) continue;
            linear *= BiquadCoefficients.Create(band, sampleRate).MagnitudeAt(frequency, sampleRate);
        }

        return 20 * Math.Log10(Math.Max(linear, 1e-9));
    }
}

/// <summary>
/// Sample provider that runs the signal through a cascade of biquad filters.
/// Coefficients can be updated live from the UI thread while audio is playing.
/// </summary>
public sealed class PeqProcessor : ISampleProvider
{
    private const int MaxBands = 16;
    private const int MaxChannels = 8;

    private readonly ISampleProvider _source;
    private readonly object _gate = new();
    private readonly double[] _b0 = new double[MaxBands];
    private readonly double[] _b1 = new double[MaxBands];
    private readonly double[] _b2 = new double[MaxBands];
    private readonly double[] _a1 = new double[MaxBands];
    private readonly double[] _a2 = new double[MaxBands];
    private readonly double[,] _z1 = new double[MaxBands, MaxChannels];
    private readonly double[,] _z2 = new double[MaxBands, MaxChannels];
    private bool _enabled = true;
    private int _bandCount;

    public PeqProcessor(ISampleProvider source)
    {
        _source = source;
        ResetCoefficients();
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    private void ResetCoefficients()
    {
        for (int i = 0; i < MaxBands; i++)
        {
            _b0[i] = 1;
            _b1[i] = _b2[i] = _a1[i] = _a2[i] = 0;
        }
        _bandCount = 0;
    }

    /// <summary>Recomputes coefficients from <paramref name="settings"/>. Safe to call while playing.</summary>
    public void Update(PeqSettings settings)
    {
        double sampleRate = WaveFormat.SampleRate;

        lock (_gate)
        {
            _enabled = settings.Enabled;
            _bandCount = Math.Min(settings.Bands.Count, MaxBands);

            for (int i = 0; i < _bandCount; i++)
            {
                var c = BiquadCoefficients.Create(settings.Bands[i], sampleRate);
                _b0[i] = c.B0;
                _b1[i] = c.B1;
                _b2[i] = c.B2;
                _a1[i] = c.A1;
                _a2[i] = c.A2;
            }

            for (int i = _bandCount; i < MaxBands; i++)
            {
                _b0[i] = 1;
                _b1[i] = _b2[i] = _a1[i] = _a2[i] = 0;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read == 0) return 0;

        int channels = Math.Clamp(WaveFormat.Channels, 1, MaxChannels);

        lock (_gate)
        {
            if (!_enabled || _bandCount == 0) return read;

            for (int i = 0; i < read; i += channels)
            {
                for (int c = 0; c < channels && i + c < read; c++)
                {
                    double x = buffer[offset + i + c];

                    for (int b = 0; b < _bandCount; b++)
                    {
                        double y = _b0[b] * x + _z1[b, c];
                        _z1[b, c] = _b1[b] * x - _a1[b] * y + _z2[b, c];
                        _z2[b, c] = _b2[b] * x - _a2[b] * y;
                        x = y;
                    }

                    buffer[offset + i + c] = (float)x;
                }
            }
        }

        return read;
    }
}

/// <summary>Wraps a sample provider and stops after a fixed number of samples.</summary>
public sealed class LengthLimitedSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private long _remaining;

    public LengthLimitedSampleProvider(ISampleProvider source, long sampleCount)
    {
        _source = source;
        _remaining = Math.Max(0, sampleCount);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        if (_remaining <= 0) return 0;
        int allowed = (int)Math.Min(count, _remaining);
        int read = _source.Read(buffer, offset, allowed);
        _remaining -= read;
        return read;
    }
}

/// <summary>Renders a PEQ-filtered and/or faded audio segment to a 16-bit WAV for clip export.</summary>
public static class PeqRenderer
{
    public static void RenderSegment(
        string sourcePath,
        TimeSpan start,
        TimeSpan end,
        PeqSettings? settings,
        string outputWav,
        double fadeSeconds = 0)
    {
        using var reader = new MediaFoundationReader(sourcePath);
        var source = reader.ToSampleProvider();

        if (start > TimeSpan.Zero)
        {
            // Media Foundation's FLAC seek is unreliable, so advance by decoding and
            // discarding samples (about 0.1 s for three minutes of FLAC).
            long skip = (long)(start.TotalSeconds * reader.WaveFormat.SampleRate) * reader.WaveFormat.Channels;
            var discard = new float[8192];
            long skipped = 0;
            while (skipped < skip)
            {
                int read = source.Read(discard, 0, (int)Math.Min(discard.Length, skip - skipped));
                if (read <= 0) break;
                skipped += read;
            }
        }

        var format = reader.WaveFormat;
        long samples = (long)Math.Max(0, (end - start).TotalSeconds * format.SampleRate) * format.Channels;
        ISampleProvider provider = source;
        if (settings is { Enabled: true } && settings.HasActiveGain)
        {
            var peq = new PeqProcessor(source);
            peq.Update(settings);
            provider = peq;
        }

        if (fadeSeconds > 0)
        {
            provider = new FadeSampleProvider(provider, samples / format.Channels, fadeSeconds);
        }

        var limited = new LengthLimitedSampleProvider(provider, samples);
        WaveFileWriter.CreateWaveFile16(outputWav, limited);
    }

}

/// <summary>Friendly starting points for the equalizer, offered before the six-band editor.</summary>
public static class PeqPresets
{
    public sealed class Preset
    {
        public Preset(string key, string name, Func<List<PeqBand>> createBands)
        {
            Key = key;
            Name = name;
            CreateBands = createBands;
        }

        public string Key { get; }
        public string Name { get; }
        public Func<List<PeqBand>> CreateBands { get; }
    }

    private static List<PeqBand> FlatBands() => PeqSettings.CreateDefaultBands();

    private static List<PeqBand> WarmBands() => new List<PeqBand>
    {
        new PeqBand { Type = PeqFilterType.LowShelf, Frequency = 120, GainDb = 4.0, Q = 0.7 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 400, GainDb = 1.5, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 800, GainDb = 0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 3000, GainDb = -1.0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 6000, GainDb = 0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.HighShelf, Frequency = 12000, GainDb = -2.0, Q = 0.7 },
    };

    private static List<PeqBand> VocalBands() => new List<PeqBand>
    {
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 250, GainDb = -2.0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 500, GainDb = 0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 800, GainDb = 1.0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 1800, GainDb = 2.5, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 3200, GainDb = 2.0, Q = 1.2 },
        new PeqBand { Type = PeqFilterType.HighShelf, Frequency = 12000, GainDb = -1.0, Q = 0.7 },
    };

    private static List<PeqBand> BrightBands() => new List<PeqBand>
    {
        new PeqBand { Type = PeqFilterType.LowShelf, Frequency = 80, GainDb = 0, Q = 0.7 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 250, GainDb = -1.0, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 800, GainDb = 0.5, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.Peak, Frequency = 2500, GainDb = 1.5, Q = 1.0 },
        new PeqBand { Type = PeqFilterType.HighShelf, Frequency = 6000, GainDb = 2.5, Q = 0.7 },
        new PeqBand { Type = PeqFilterType.HighShelf, Frequency = 12000, GainDb = 2.0, Q = 0.7 },
    };

    public static IReadOnlyList<Preset> All { get; } = new[]
    {
        new Preset("Flat", "原声", FlatBands),
        new Preset("Warm", "温暖", WarmBands),
        new Preset("Vocal", "人声", VocalBands),
        new Preset("Bright", "明亮", BrightBands),
    };

    /// <summary>Returns the preset whose bands exactly match the current settings, or null.</summary>
    public static Preset? Match(PeqSettings settings)
    {
        foreach (var preset in All)
        {
            var bands = preset.CreateBands();
            if (bands.Count != settings.Bands.Count) continue;

            bool same = true;
            for (int i = 0; i < bands.Count; i++)
            {
                var a = bands[i];
                var b = settings.Bands[i];
                if (a.Type != b.Type ||
                    Math.Abs(a.Frequency - b.Frequency) > 0.05 ||
                    Math.Abs(a.GainDb - b.GainDb) > 0.01 ||
                    Math.Abs(a.Q - b.Q) > 0.005 ||
                    a.Enabled != b.Enabled)
                {
                    same = false;
                    break;
                }
            }

            if (same) return preset;
        }

        return null;
    }
}
