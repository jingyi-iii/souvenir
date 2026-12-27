using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Souvenir.Services;

/// <summary>One FLAC stream: the header (for Matroska CodecPrivate) and the audio frames.</summary>
public sealed class FlacEncodedStream
{
    public byte[] Header { get; init; } = Array.Empty<byte>();
    public List<byte[]> Frames { get; init; } = new();
    public List<int> FrameSamples { get; init; } = new();
}

/// <summary>
/// Minimal P/Invoke wrapper around libFLAC's stream encoder (the BSD-3-Clause FLAC codec library).
/// It receives float samples and produces a complete native FLAC stream, one frame per block.
/// </summary>
public static class FlacEncoder
{
    private const string Library = "FLAC";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WriteCallback(
        IntPtr encoder, IntPtr buffer, UIntPtr bytes, uint samples, uint currentFrame, IntPtr clientData);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr FLAC__stream_encoder_new();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FLAC__stream_encoder_delete(IntPtr encoder);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_verify(IntPtr encoder, int value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_compression_level(IntPtr encoder, uint level);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_channels(IntPtr encoder, uint channels);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_bits_per_sample(IntPtr encoder, uint bitsPerSample);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_sample_rate(IntPtr encoder, uint sampleRate);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_blocksize(IntPtr encoder, uint blockSize);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_set_total_samples_estimate(IntPtr encoder, ulong samples);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_init_stream(
        IntPtr encoder, WriteCallback writeCallback, IntPtr seekCallback, IntPtr tellCallback,
        IntPtr metadataCallback, IntPtr clientData);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_process_interleaved(IntPtr encoder, int[] buffer, uint samples);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FLAC__stream_encoder_finish(IntPtr encoder);

    /// <summary>
    /// Encodes <paramref name="totalFrames"/> frames from <paramref name="source"/> as FLAC.
    /// Frame timestamps follow from the per-frame sample counts (all frames are a fixed 4096
    /// samples except the last one).
    /// </summary>
    public static FlacEncodedStream Encode(ISampleProvider source, long totalFrames, int bitsPerSample, uint compressionLevel = 5)
    {
        int channels = source.WaveFormat.Channels;
        int sampleRate = source.WaveFormat.SampleRate;
        const uint blockSize = 4096;

        var header = new MemoryStream();
        var frames = new List<byte[]>();
        var frameSamples = new List<int>();

        WriteCallback write = (encoder, buffer, byteCount, samples, frame, clientData) =>
        {
            int count = checked((int)byteCount.ToUInt64());
            var bytes = new byte[count];
            Marshal.Copy(buffer, bytes, 0, count);

            if (samples == 0)
            {
                header.Write(bytes, 0, count); // "fLaC" + metadata blocks
            }
            else
            {
                frames.Add(bytes);              // libFLAC calls this once per encoded frame
                frameSamples.Add((int)samples);
            }

            return 0;
        };
        IntPtr encoder = IntPtr.Zero;
        try
        {
            encoder = FLAC__stream_encoder_new();
            if (encoder == IntPtr.Zero) throw new InvalidOperationException("libFLAC could not create an encoder.");

            Check(FLAC__stream_encoder_set_compression_level(encoder, compressionLevel), "compression level");
            Check(FLAC__stream_encoder_set_channels(encoder, (uint)channels), "channels");
            Check(FLAC__stream_encoder_set_bits_per_sample(encoder, (uint)bitsPerSample), "bits per sample");
            Check(FLAC__stream_encoder_set_sample_rate(encoder, (uint)sampleRate), "sample rate");
            Check(FLAC__stream_encoder_set_blocksize(encoder, blockSize), "block size");
            Check(FLAC__stream_encoder_set_verify(encoder, 1), "verify");
            FLAC__stream_encoder_set_total_samples_estimate(encoder, (ulong)totalFrames);

            int init = FLAC__stream_encoder_init_stream(encoder, write, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (init != 0) throw new InvalidOperationException($"libFLAC init failed: {init}");

            var floatBuffer = new float[blockSize * channels];
            var intBuffer = new int[blockSize * channels];
            long remaining = totalFrames;

            while (remaining > 0)
            {
                int wantFrames = (int)Math.Min(blockSize, remaining);
                int wantFloats = wantFrames * channels;
                int got = 0;
                while (got < wantFloats)
                {
                    int read = source.Read(floatBuffer, got, wantFloats - got);
                    if (read <= 0) break;
                    got += read;
                }

                int gotFrames = got / channels;
                if (gotFrames == 0) break;
                if (got % channels != 0) throw new InvalidOperationException("Sample provider returned a partial frame.");

                double scale = Math.Pow(2, bitsPerSample - 1);
                int max = (1 << (bitsPerSample - 1)) - 1;
                int min = -(1 << (bitsPerSample - 1));
                for (int i = 0; i < gotFrames * channels; i++)
                {
                    double v = Math.Round(floatBuffer[i] * scale, MidpointRounding.AwayFromZero);
                    if (v > max) v = max;
                    if (v < min) v = min;
                    intBuffer[i] = (int)v;
                }

                if (FLAC__stream_encoder_process_interleaved(encoder, intBuffer, (uint)gotFrames) == 0)
                {
                    throw new InvalidOperationException("libFLAC rejected an audio block.");
                }

                remaining -= gotFrames;
            }

            Check(FLAC__stream_encoder_finish(encoder), "finish");
            FLAC__stream_encoder_delete(encoder);
            encoder = IntPtr.Zero;

            return new FlacEncodedStream
            {
                Header = header.ToArray(),
                Frames = frames,
                FrameSamples = frameSamples,
            };
        }
        finally
        {
            if (encoder != IntPtr.Zero) FLAC__stream_encoder_delete(encoder);
        }
    }

    private static void Check(int ok, string what)
    {
        if (ok == 0) throw new InvalidOperationException($"libFLAC call failed: {what}");
    }
}
