using NAudio.Wave;

namespace Souvenir.Services;

/// <summary>
/// Smooth raised-cosine gain envelope for the first and last part of a clip.
/// The envelope only changes gain; it never changes the clip length.
/// </summary>
public static class AudioFade
{
    public const double DefaultSeconds = 1.0;

    public static long FadeFrameCount(int sampleRate, long totalFrames, double seconds)
    {
        if (sampleRate <= 0 || totalFrames <= 0 || seconds <= 0) return 0;

        long requested = (long)Math.Round(seconds * sampleRate);
        // Fades must not overlap on a very short segment.
        return Math.Min(requested, totalFrames / 2);
    }

    public static float GainAt(long frame, long totalFrames, long fadeFrames)
    {
        if (fadeFrames <= 0 || totalFrames <= 0) return 1f;

        double gain = 1.0;
        if (frame < fadeFrames)
            gain = Math.Min(gain, Ramp(frame, fadeFrames));

        long tail = totalFrames - 1 - frame;
        if (tail < fadeFrames)
            gain = Math.Min(gain, Ramp(tail, fadeFrames));

        return (float)gain;
    }

    private static double Ramp(long position, long fadeFrames)
    {
        if (fadeFrames <= 1) return position <= 0 ? 0 : 1;

        double t = Math.Clamp(position / (double)(fadeFrames - 1), 0, 1);
        return 0.5 - 0.5 * Math.Cos(Math.PI * t);
    }
}

/// <summary>
/// Applies <see cref="AudioFade"/> to an interleaved float stream and limits it
/// to the requested number of frames.
/// </summary>
public sealed class FadeSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly long _totalFrames;
    private readonly long _fadeFrames;
    private readonly int _channels;
    private long _samplePosition;

    public FadeSampleProvider(ISampleProvider source, long totalFrames, double seconds)
    {
        _source = source;
        _channels = Math.Max(1, source.WaveFormat.Channels);
        _totalFrames = Math.Max(0, totalFrames);
        _fadeFrames = AudioFade.FadeFrameCount(source.WaveFormat.SampleRate, _totalFrames, seconds);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        long remaining = _totalFrames * _channels - _samplePosition;
        if (remaining <= 0) return 0;

        int allowed = (int)Math.Min(count, remaining);
        int read = _source.Read(buffer, offset, allowed);
        if (read == 0) return 0;

        if (_fadeFrames > 0)
        {
            long frame = _samplePosition / _channels;
            int channel = (int)(_samplePosition % _channels);
            long fadeOutStart = _totalFrames - _fadeFrames;

            for (int i = 0; i < read; i++)
            {
                if (frame < _fadeFrames || frame >= fadeOutStart)
                    buffer[offset + i] *= AudioFade.GainAt(frame, _totalFrames, _fadeFrames);

                if (++channel == _channels)
                {
                    channel = 0;
                    frame++;
                }
            }
        }

        _samplePosition += read;
        return read;
    }
}
