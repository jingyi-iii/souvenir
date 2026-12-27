using System.Buffers.Binary;
using System.Text;

namespace Souvenir.Services;

/// <summary>
/// A deliberately small Matroska writer: one H.264 video track and one FLAC audio track,
/// keyframe-aligned Clusters with SimpleBlocks, Cues and a couple of title Tags.
/// No seeking to patch headers: the whole Segment payload is built in memory, then the
/// EBML header and Segment (with an explicit size) are written.
/// </summary>
internal static class MkvWriter
{
    private sealed class Block
    {
        public long TimeMs { get; init; }
        public int Track { get; init; }
        public bool Keyframe { get; init; }
        public byte[] Data { get; init; } = Array.Empty<byte>();
    }

    // EBML / Matroska element IDs we use
    private const uint IdEbml = 0x1A45DFA3;
    private const uint IdSegment = 0x18538067;
    private const uint IdInfo = 0x1549A966;
    private const uint IdTracks = 0x1654AE6B;
    private const uint IdCluster = 0x1F43B675;
    private const uint IdCues = 0x1C53BB6B;
    private const uint IdTags = 0x1254C367;

    public static void Write(
        string path,
        byte[] avcConfig,
        IReadOnlyList<VideoPacket> videoPackets,
        int width,
        int height,
        FlacEncodedStream flac,
        int sampleRate,
        int channels,
        int bitDepth,
        long durationMs,
        string? title = null,
        string? artist = null)
    {
        // --- EBML header
        byte[] ebml = Concat(
            N(0x4286, 1),            // EBMLVersion
            N(0x42F7, 1),            // EBMLReadVersion
            N(0x42F2, 4),            // EBMLMaxIDLength
            N(0x42F3, 8),            // EBMLMaxSizeLength
            S(0x4282, "matroska"),   // DocType
            N(0x4287, 4),            // DocTypeVersion
            N(0x4285, 2));           // DocTypeReadVersion

        // --- Info
        byte[] info = Concat(
            N(0x2AD7B1, 1_000_000),  // TimecodeScale: 1 ms
            S(0x4D80, "Souvenir"),   // MuxingApp
            S(0x5741, "Souvenir"),   // WritingApp
            F(0x4489, durationMs));  // Duration in timecode units

        // --- Tracks: video (1) + FLAC audio (2)
        byte[] video = Concat(
            N(0xB0, (ulong)width), N(0xBA, (ulong)height),
            N(0x54B0, (ulong)width), N(0x54BA, (ulong)height),
            N(0x9A, 2)); // FlagInterlaced: progressive

        byte[] videoTrack = Concat(
            N(0xD7, 1), N(0x73C5, 1), N(0x83, 1), N(0x88, 1),
            S(0x86, "V_MPEG4/ISO/AVC"), B(0x63A2, avcConfig), S(0x22B59C, "und"),
            N(0x23E383, 33_333_333UL), // DefaultDuration: 30 fps in ns
            El(0xE0, video));

        byte[] audio = Concat(
            F(0xB5, sampleRate), N(0x9F, (ulong)channels), N(0x6264, (ulong)bitDepth));

        byte[] audioTrack = Concat(
            N(0xD7, 2), N(0x73C5, 2), N(0x83, 2), N(0x88, 1),
            S(0x86, "A_FLAC"), B(0x63A2, flac.Header), S(0x22B59C, "und"),
            El(0xE1, audio));

        byte[] tracks = El(IdTracks, Concat(El(0xAE, videoTrack), El(0xAE, audioTrack)));

        // --- Blocks: video in decode order, then audio frames at their sample time.
        var allBlocks = new List<Block>(videoPackets.Count + flac.Frames.Count);
        foreach (var p in videoPackets)
        {
            allBlocks.Add(new Block { TimeMs = p.TimestampMs, Track = 1, Keyframe = p.IsKeyframe, Data = p.Data });
        }

        long audioSample = 0;
        for (int i = 0; i < flac.Frames.Count; i++)
        {
            long ms = (long)Math.Round(audioSample * 1000.0 / sampleRate);
            allBlocks.Add(new Block { TimeMs = ms, Track = 2, Keyframe = true, Data = flac.Frames[i] });
            audioSample += flac.FrameSamples[i];
        }

        // OrderBy is stable, so equal-timestamp video packets keep their decode order.
        var blocks = allBlocks.OrderBy(b => b.TimeMs).ThenBy(b => b.Track).ToList();

        using var segment = new MemoryStream();
        WriteElement(segment, IdInfo, info);
        segment.Write(tracks);

        var cues = new List<(long TimeMs, long Position)>();

        int index = 0;
        while (index < blocks.Count)
        {
            long clusterTime = blocks[index].TimeMs;
            using var cluster = new MemoryStream();
            cluster.Write(N(0xE7, (ulong)clusterTime));

            int next = index;
            while (next < blocks.Count)
            {
                if (next > index)
                {
                    if (blocks[next].TimeMs - clusterTime > 30_000) break;
                    if (blocks[next].Track == 1 && blocks[next].Keyframe) break; // start a cluster on a keyframe
                }

                WriteSimpleBlock(cluster, blocks[next], clusterTime);
                next++;
            }

            cues.Add((clusterTime, segment.Position));
            WriteElement(segment, IdCluster, cluster.ToArray());
            index = next;
        }

        // --- Cues: seek points for each cluster (relative to the start of the Segment's data).
        if (cues.Count > 0)
        {
            using var cueBody = new MemoryStream();
            foreach (var (timeMs, position) in cues)
            {
                byte[] positions = Concat(N(0xF7, 1), N(0xF1, (ulong)position));
                byte[] point = Concat(N(0xB3, (ulong)timeMs), El(0xB7, positions));
                cueBody.Write(El(0xBB, point));
            }

            WriteElement(segment, IdCues, cueBody.ToArray());
        }

        // --- Tags: title / artist for players that show them.
        if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(artist))
        {
            using var tagBody = new MemoryStream();
            tagBody.Write(El(0x63C0, Array.Empty<byte>())); // Targets (applies to all tracks)
            if (!string.IsNullOrWhiteSpace(title))
            {
                tagBody.Write(El(0x67C8, Concat(S(0x45A3, "TITLE"), S(0x4487, title!))));
            }

            if (!string.IsNullOrWhiteSpace(artist))
            {
                tagBody.Write(El(0x67C8, Concat(S(0x45A3, "ARTIST"), S(0x4487, artist!))));
            }

            WriteElement(segment, IdTags, El(0x7373, tagBody.ToArray()));
        }

        // --- File = EBML header + Segment(id, size, payload)
        using var file = File.Create(path);
        WriteElement(file, IdEbml, ebml);
        file.Write(IdBytes(IdSegment));
        WriteSize(file, segment.Length);
        segment.Position = 0;
        segment.CopyTo(file);
    }

    private static void WriteSimpleBlock(Stream stream, Block block, long clusterTimeMs)
    {
        long relative = block.TimeMs - clusterTimeMs;
        if (relative < short.MinValue || relative > short.MaxValue)
        {
            throw new InvalidOperationException("Block timecode is outside the SimpleBlock range.");
        }

        long payloadSize = 1 + 2 + 1 + block.Data.Length;
        stream.Write(IdBytes(0xA3));
        WriteSize(stream, payloadSize);
        stream.WriteByte((byte)(0x80 | block.Track)); // track number as a 1-byte VINT
        stream.WriteByte((byte)((relative >> 8) & 0xFF));
        stream.WriteByte((byte)(relative & 0xFF));
        stream.WriteByte((byte)(block.Keyframe ? 0x80 : 0));
        stream.Write(block.Data);
    }

    // ---------------------------------------------------------------- EBML primitives

    private static byte[] IdBytes(uint id)
    {
        var bytes = new byte[4];
        for (int i = 3; i >= 0; i--)
        {
            bytes[i] = (byte)(id & 0xFF);
            id >>= 8;
        }

        int start = 0;
        while (start < 3 && bytes[start] == 0) start++;
        return bytes[start..];
    }

    private static void WriteSize(Stream stream, long value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));

        int length = 1;
        while (length < 8 && value >= (1L << (7 * length)) - 1) length++;

        for (int i = length - 1; i >= 0; i--)
        {
            byte b = (byte)(value >> (8 * i));
            if (i == length - 1) b |= (byte)(1 << (8 - length));
            stream.WriteByte(b);
        }
    }

    private static byte[] El(uint id, byte[] payload)
    {
        using var stream = new MemoryStream();
        WriteElement(stream, id, payload);
        return stream.ToArray();
    }

    private static void WriteElement(Stream stream, uint id, byte[] payload)
    {
        stream.Write(IdBytes(id));
        WriteSize(stream, payload.Length);
        stream.Write(payload);
    }

    private static byte[] N(uint id, ulong value) => El(id, UIntBytes(value));

    private static byte[] S(uint id, string value) => El(id, Encoding.UTF8.GetBytes(value));

    private static byte[] F(uint id, double value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        return El(id, bytes);
    }

    private static byte[] B(uint id, byte[] data) => El(id, data);

    private static byte[] UIntBytes(ulong value)
    {
        if (value == 0) return new byte[] { 0 };
        int length = 0;
        for (ulong v = value; v > 0; v >>= 8) length++;
        var bytes = new byte[length];
        for (int i = length - 1; i >= 0; i--)
        {
            bytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        return bytes;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var stream = new MemoryStream();
        foreach (var part in parts) stream.Write(part);
        return stream.ToArray();
    }
}
