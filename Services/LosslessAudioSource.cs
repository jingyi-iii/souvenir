using NAudio.Wave;

namespace Souvenir.Services;

/// <summary>
/// The audio segment for a lossless export: decode from the source file, skip to the start
/// by decoding-and-discarding (Media Foundation's FLAC seek is unreliable), optionally run
/// through the PEQ and fade envelope in float, and expose exactly the requested sample
/// count to the FLAC encoder.
/// </summary>
internal sealed class LosslessAudioSource : IDisposable
{
    private readonly MediaFoundationReader _reader;

    public LosslessAudioSource(
        string sourcePath,
        TimeSpan start,
        TimeSpan end,
        PeqSettings? peq,
        double fadeSeconds = 0)
    {
        _reader = new MediaFoundationReader(sourcePath);

        var format = _reader.WaveFormat;
        SampleRate = format.SampleRate;
        Channels = format.Channels;
        TotalFrames = (long)Math.Max(0, (end - start).TotalSeconds * SampleRate);
        Provider = _reader.ToSampleProvider();

        if (start > TimeSpan.Zero)
        {
            long skip = (long)(start.TotalSeconds * SampleRate) * Channels;
            var discard = new float[8192];
            long skipped = 0;
            while (skipped < skip)
            {
                int read = Provider.Read(discard, 0, (int)Math.Min(discard.Length, skip - skipped));
                if (read <= 0) break;
                skipped += read;
            }
        }

        bool eqActive = peq is { Enabled: true } && peq.HasActiveGain;
        if (eqActive)
        {
            var processor = new PeqProcessor(Provider);
            processor.Update(peq!);
            Provider = processor;
            BitsPerSample = 24; // keep the filtered float result without dropping back to 16 bit
        }
        else
        {
            BitsPerSample = format.BitsPerSample is 16 or 24 ? format.BitsPerSample : 24;
        }

        if (fadeSeconds > 0)
        {
            Provider = new FadeSampleProvider(Provider, TotalFrames, fadeSeconds);
        }
    }

    public ISampleProvider Provider { get; private set; }
    public int SampleRate { get; }
    public int Channels { get; }
    public int BitsPerSample { get; }
    public long TotalFrames { get; }

    public void Dispose() => _reader.Dispose();
}
