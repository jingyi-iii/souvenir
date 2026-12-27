using System.Buffers.Binary;
using System.Text;

namespace Souvenir.Services;

internal sealed class VideoPacket
{
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public long TimestampMs { get; init; }
    public bool IsKeyframe { get; init; }
}

internal sealed class Mp4VideoInfo
{
    public byte[] AvcConfig { get; init; } = Array.Empty<byte>();
    public List<VideoPacket> Packets { get; init; } = new();
    public long DurationMs { get; init; }
}

/// <summary>
/// Pulls the H.264 video track (samples + AVCDecoderConfigurationRecord) out of the MP4
/// MediaComposition just rendered, so it can be re-muxed with a lossless FLAC audio track.
/// Handles the sample tables the composition writes: stsz / stts / stsc / stco / stss.
/// </summary>
internal static class Mp4VideoReader
{
    private readonly struct Box
    {
        public Box(string type, int start, int end) { Type = type; Start = start; End = end; }
        public string Type { get; }
        public int Start { get; }
        public int End { get; }
    }

    private static int U32(byte[] d, int p) => (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
    private static ulong U64(byte[] d, int p) => BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(p));

    private static List<Box> Children(byte[] d, int start, int end)
    {
        var result = new List<Box>();
        int pos = start;
        while (pos + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(pos));
            int header = 8;
            if (size == 1)
            {
                size = (long)U64(d, pos + 8);
                header = 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }

            if (size < header || pos + size > end) break;
            result.Add(new Box(Encoding.ASCII.GetString(d, pos + 4, 4), pos + header, (int)(pos + size)));
            pos += (int)size;
        }

        return result;
    }

    private static Box One(List<Box> boxes, string type)
    {
        foreach (var b in boxes)
        {
            if (b.Type == type) return b;
        }

        throw new InvalidDataException($"MP4 is missing a '{type}' box.");
    }

    private static bool Has(List<Box> boxes, string type)
    {
        foreach (var b in boxes)
        {
            if (b.Type == type) return true;
        }

        return false;
    }

    public static Mp4VideoInfo Read(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        var moov = One(Children(d, 0, d.Length), "moov");

        Box videoTrak = default;
        bool found = false;
        foreach (var trak in Children(d, moov.Start, moov.End))
        {
            if (trak.Type != "trak") continue;
            var mdiaList = Children(d, trak.Start, trak.End);
            if (!Has(mdiaList, "mdia")) continue;
            var mdia = One(mdiaList, "mdia");
            var hdlr = One(Children(d, mdia.Start, mdia.End), "hdlr");
            string handler = Encoding.ASCII.GetString(d, hdlr.Start + 8, 4);
            if (handler == "vide")
            {
                videoTrak = trak;
                found = true;
                break;
            }
        }

        if (!found) throw new InvalidDataException("MP4 has no video track.");

        var mdiaBox = One(Children(d, videoTrak.Start, videoTrak.End), "mdia");
        var mdhd = One(Children(d, mdiaBox.Start, mdiaBox.End), "mdhd");
        bool mdhdV1 = d[mdhd.Start] == 1;
        int timescale = mdhdV1 ? U32(d, mdhd.Start + 20) : U32(d, mdhd.Start + 12);

        var minf = One(Children(d, mdiaBox.Start, mdiaBox.End), "minf");
        var stbl = One(Children(d, minf.Start, minf.End), "stbl");
        var stblChildren = Children(d, stbl.Start, stbl.End);

        // avcC lives inside the avc1 sample entry.
        byte[] avcConfig = Array.Empty<byte>();
        var stsd = One(stblChildren, "stsd");
        var entries = Children(d, stsd.Start + 8, stsd.End);
        foreach (var entry in entries)
        {
            if (entry.Type != "avc1" && entry.Type != "avc3") continue;
            var marker = Encoding.ASCII.GetBytes("avcC");
            int idx = d.AsSpan(entry.Start, entry.End - entry.Start).IndexOf(marker);
            if (idx > 4)
            {
                int boxStart = entry.Start + idx - 4;
                int size = U32(d, boxStart);
                if (size >= 8 && boxStart + size <= entry.End)
                {
                    avcConfig = new byte[size - 8];
                    Array.Copy(d, boxStart + 8, avcConfig, 0, size - 8);
                }
            }

            break;
        }

        if (avcConfig.Length == 0) throw new InvalidDataException("MP4 video has no avcC configuration.");

        // sample sizes
        var stsz = One(stblChildren, "stsz");
        int sampleSize = U32(d, stsz.Start + 4);
        int sampleCount = U32(d, stsz.Start + 8);
        int[] sizes = new int[sampleCount];
        if (sampleSize != 0)
        {
            Array.Fill(sizes, sampleSize);
        }
        else
        {
            for (int i = 0; i < sampleCount; i++) sizes[i] = U32(d, stsz.Start + 12 + i * 4);
        }

        // decode timestamps
        var stts = One(stblChildren, "stts");
        int sttsCount = U32(d, stts.Start + 4);
        var decodeTimes = new long[sampleCount];
        long tick = 0;
        int sample = 0;
        for (int i = 0; i < sttsCount; i++)
        {
            int count = U32(d, stts.Start + 8 + i * 8);
            int delta = U32(d, stts.Start + 12 + i * 8);
            for (int k = 0; k < count && sample < sampleCount; k++)
            {
                decodeTimes[sample++] = tick;
                tick += delta;
            }
        }

        long totalTicks = tick;

        // composition offsets: present only when the video uses B frames
        int[] composition = new int[sampleCount];
        bool hasComposition = false;
        foreach (var b in stblChildren)
        {
            if (b.Type != "ctts") continue;
            hasComposition = true;
            int cttsCount = U32(d, b.Start + 4);
            int q = 0;
            for (int i = 0; i < cttsCount; i++)
            {
                int count = U32(d, b.Start + 8 + i * 8);
                int offset = d[b.Start] == 1
                    ? BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(b.Start + 12 + i * 8))
                    : U32(d, b.Start + 12 + i * 8);
                for (int k = 0; k < count && q < sampleCount; k++) composition[q++] = offset;
            }
        }

        if (hasComposition && composition.Any(offset => offset != 0))
        {
            throw new NotSupportedException("This video stream uses composition offsets (B frames); lossless re-mux is not supported.");
        }
        // keyframes (stss): absent means every sample is a keyframe
        bool[] key = new bool[sampleCount];
        bool hasStss = false;
        foreach (var b in stblChildren)
        {
            if (b.Type != "stss") continue;
            hasStss = true;
            int count = U32(d, b.Start + 4);
            for (int i = 0; i < count; i++)
            {
                int number = U32(d, b.Start + 8 + i * 4) - 1;
                if (number >= 0 && number < sampleCount) key[number] = true;
            }
        }

        if (!hasStss) Array.Fill(key, true);

        // chunk offsets
        long[] chunkOffsets;
        if (Has(stblChildren, "stco"))
        {
            var stco = One(stblChildren, "stco");
            int count = U32(d, stco.Start + 4);
            chunkOffsets = new long[count];
            for (int i = 0; i < count; i++) chunkOffsets[i] = U32(d, stco.Start + 8 + i * 4);
        }
        else
        {
            var co64 = One(stblChildren, "co64");
            int count = U32(d, co64.Start + 4);
            chunkOffsets = new long[count];
            for (int i = 0; i < count; i++) chunkOffsets[i] = (long)U64(d, co64.Start + 8 + i * 8);
        }

        // sample-to-chunk mapping → file offset per sample
        var stsc = One(stblChildren, "stsc");
        int stscCount = U32(d, stsc.Start + 4);
        var sc = new List<(int FirstChunk, int SamplesPerChunk)>();
        for (int i = 0; i < stscCount; i++)
        {
            sc.Add((U32(d, stsc.Start + 8 + i * 12), U32(d, stsc.Start + 12 + i * 12)));
        }

        long[] fileOffsets = new long[sampleCount];
        int s = 0;
        int scIndex = 0;
        for (int c = 1; c <= chunkOffsets.Length && s < sampleCount; c++)
        {
            while (scIndex + 1 < sc.Count && sc[scIndex + 1].FirstChunk <= c) scIndex++;
            int perChunk = sc[scIndex].SamplesPerChunk;
            long offset = chunkOffsets[c - 1];
            for (int k = 0; k < perChunk && s < sampleCount; k++)
            {
                fileOffsets[s] = offset;
                offset += sizes[s];
                s++;
            }
        }

        if (s != sampleCount) throw new InvalidDataException("MP4 sample tables do not cover all samples.");

        var packets = new List<VideoPacket>(sampleCount);
        for (int i = 0; i < sampleCount; i++)
        {
            long pts = decodeTimes[i] + composition[i];
            var data = new byte[sizes[i]];
            Array.Copy(d, fileOffsets[i], data, 0, sizes[i]);
            packets.Add(new VideoPacket
            {
                Data = data,
                TimestampMs = (long)Math.Round(pts * 1000.0 / timescale),
                IsKeyframe = key[i],
            });
        }

        return new Mp4VideoInfo
        {
            AvcConfig = avcConfig,
            Packets = packets,
            DurationMs = (long)Math.Round(totalTicks * 1000.0 / timescale),
        };
    }
}
