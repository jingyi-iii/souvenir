using System.Text;

namespace Souvenir.Services;

/// <summary>
/// Minimal metadata reader for MP3 (ID3v2), FLAC (Vorbis comment + PICTURE),
/// MP4/M4A (iTunes ilst atoms) and WAV (id3 chunk).
/// </summary>
public static class TagReader
{
    private static readonly string[] Extensions =
    {
        ".mp3", ".flac", ".m4a", ".m4b", ".mp4", ".aac", ".wav",
    };

    static TagReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static Models.Track Read(string path)
    {
        var track = new Models.Track
        {
            FilePath = path,
            Title = Path.GetFileNameWithoutExtension(path),
        };

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024);
            ReadCore(stream, track);
        }
        catch
        {
            // Unreadable or unsupported file: fall back to the file name.
        }

        track.Title = string.IsNullOrWhiteSpace(track.Title) ? Path.GetFileNameWithoutExtension(path) : track.Title.Trim();
        track.Artist = track.Artist?.Trim() ?? "";
        track.Album = track.Album?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(track.Lyrics))
        {
            track.Lyrics = TryReadSidecarLyrics(path);
        }

        return track;
    }

    private static void ReadCore(Stream s, Models.Track t)
    {
        var head = new byte[12];
        int n = ReadFull(s, head, 12);
        s.Position = 0;

        if (n >= 4 && head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C')
        {
            ReadFlac(s, t);
            return;
        }

        if (n >= 3 && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
        {
            ReadId3(s, t);
            return;
        }

        if (n >= 8 && head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p')
        {
            ReadMp4(s, t);
            return;
        }

        if (n >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F')
        {
            ReadWav(s, t);
        }
    }

    // ---------------------------------------------------------------- MP3 / ID3

    private static void ReadId3(Stream s, Models.Track t)
    {
        s.Position = 0;
        ReadId3Core(s, t);
    }

    /// <summary>Parses an ID3v2 tag at the current stream position.</summary>
    private static void ReadId3Core(Stream s, Models.Track t)
    {
        var header = new byte[10];
        if (ReadFull(s, header, 10) < 10) return;
        if (header[0] != 'I' || header[1] != 'D' || header[2] != '3') return;

        int version = header[3];
        int flags = header[5];
        int size = ((header[6] & 0x7F) << 21) | ((header[7] & 0x7F) << 14) | ((header[8] & 0x7F) << 7) | (header[9] & 0x7F);
        if (size <= 0 || size > 48 * 1024 * 1024) return;

        var data = new byte[size];
        if (ReadFull(s, data, size) != size) return;

        if ((flags & 0x80) != 0) data = Desynchronize(data);

        int offset = 0;
        if ((flags & 0x40) != 0 && data.Length >= 4)
        {
            offset = version == 4
                ? 4 + SyncSafe(data, 0)
                : 4 + ((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]);
        }

        if (version == 2) ParseId3v22(data, offset, t);
        else ParseId3v23(data, offset, version, t);

        if (string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Artist))
        {
            ReadId3v1(s, t);
        }
    }

    private static void ParseId3v23(byte[] data, int offset, int version, Models.Track t)
    {
        var pictures = new List<(int Type, byte[] Data)>();
        int p = Math.Max(0, offset);

        while (p + 10 <= data.Length)
        {
            if (data[p] == 0) break;

            string id = Encoding.ASCII.GetString(data, p, 4);
            int frameSize = version == 4 ? SyncSafe(data, p + 4)
                                         : (data[p + 4] << 24) | (data[p + 5] << 16) | (data[p + 6] << 8) | data[p + 7];
            int frameFlags = (data[p + 8] << 8) | data[p + 9];
            p += 10;

            if (frameSize <= 0 || p + frameSize > data.Length) break;

            var frame = new byte[frameSize];
            Buffer.BlockCopy(data, p, frame, 0, frameSize);
            p += frameSize;

            if ((frameFlags & 0x000C) != 0) continue; // compressed / encrypted
            if (frame.Length == 0) continue;

            switch (id)
            {
                case "TIT2":
                    t.Title = DecodeTextFrame(frame);
                    break;
                case "TPE1":
                    t.Artist = DecodeTextFrame(frame);
                    break;
                case "TALB":
                    t.Album = DecodeTextFrame(frame);
                    break;
                case "APIC":
                    if (ParseApic(frame) is { } apic) pictures.Add(apic);
                    break;
                case "USLT":
                    t.Lyrics ??= DecodeLyricsFrame(frame);
                    break;
            }
        }

        ApplyPictures(pictures, t);
    }

    private static void ParseId3v22(byte[] data, int offset, Models.Track t)
    {
        int p = Math.Max(0, offset);
        while (p + 6 <= data.Length)
        {
            if (data[p] == 0) break;

            string id = Encoding.ASCII.GetString(data, p, 3);
            int frameSize = (data[p + 3] << 16) | (data[p + 4] << 8) | data[p + 5];
            p += 6;

            if (frameSize <= 0 || p + frameSize > data.Length) break;

            var frame = new byte[frameSize];
            Buffer.BlockCopy(data, p, frame, 0, frameSize);
            p += frameSize;

            if (frame.Length == 0) continue;

            switch (id)
            {
                case "TT2":
                    t.Title = DecodeTextFrame(frame);
                    break;
                case "TP1":
                    t.Artist = DecodeTextFrame(frame);
                    break;
                case "TAL":
                    t.Album = DecodeTextFrame(frame);
                    break;
                case "PIC":
                    if (ParseApic22(frame) is { } pic) t.Cover ??= pic.Data;
                    break;
                case "ULT":
                    t.Lyrics ??= DecodeLyricsFrame(frame);
                    break;
            }
        }
    }

    private static string DecodeTextFrame(byte[] frame)
    {
        if (frame.Length < 2) return "";
        int encoding = frame[0];
        string value = DecodeString(frame, 1, frame.Length - 1, encoding);
        var parts = value.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" / ", parts);
    }

    private static string DecodeLyricsFrame(byte[] frame)
    {
        if (frame.Length < 6) return "";
        int encoding = frame[0];
        int p = 4; // encoding + 3 byte language
        p = SkipTerminated(frame, p, encoding);
        if (p < 0 || p >= frame.Length) return "";
        return DecodeString(frame, p, frame.Length - p, encoding);
    }

    private static (int Type, byte[] Data)? ParseApic(byte[] frame)
    {
        if (frame.Length < 5) return null;
        int encoding = frame[0];
        int mimeEnd = Array.IndexOf(frame, (byte)0, 1);
        if (mimeEnd < 0) return null;
        int p = mimeEnd + 1;
        if (p >= frame.Length) return null;
        int type = frame[p++];
        p = SkipTerminated(frame, p, encoding);
        if (p < 0 || p >= frame.Length) return null;

        var image = new byte[frame.Length - p];
        Buffer.BlockCopy(frame, p, image, 0, image.Length);
        return (type, image);
    }

    private static (int Type, byte[] Data)? ParseApic22(byte[] frame)
    {
        if (frame.Length < 6) return null;
        int p = 4; // encoding + 3 byte image format
        int type = frame[p++];
        p = SkipTerminated(frame, p, frame[0]);
        if (p < 0 || p >= frame.Length) return null;

        var image = new byte[frame.Length - p];
        Buffer.BlockCopy(frame, p, image, 0, image.Length);
        return (type, image);
    }

    private static void ApplyPictures(List<(int Type, byte[] Data)> pictures, Models.Track t)
    {
        if (pictures.Count == 0) return;

        var front = pictures.FirstOrDefault(p => p.Type == 3);
        t.Cover = front.Data ?? pictures.OrderByDescending(p => p.Data.Length).First().Data;
    }

    private static void ReadId3v1(Stream s, Models.Track t)
    {
        if (s.Length < 128) return;
        s.Position = s.Length - 128;
        var tag = new byte[128];
        if (ReadFull(s, tag, 128) != 128) return;
        if (tag[0] != 'T' || tag[1] != 'A' || tag[2] != 'G') return;

        if (string.IsNullOrWhiteSpace(t.Title))
            t.Title = DecodeString(tag, 3, 30, 0);
        if (string.IsNullOrWhiteSpace(t.Artist))
            t.Artist = DecodeString(tag, 33, 30, 0);
        if (string.IsNullOrWhiteSpace(t.Album))
            t.Album = DecodeString(tag, 63, 30, 0);
    }

    // -------------------------------------------------------------------- FLAC

    private static void ReadFlac(Stream s, Models.Track t)
    {
        s.Position = 4;
        var header = new byte[4];
        var pictures = new List<(int Type, byte[] Data)>();

        while (ReadFull(s, header, 4) == 4)
        {
            bool last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];

            if (type == 4 || type == 6)
            {
                var block = new byte[length];
                if (ReadFull(s, block, length) != length) return;

                if (type == 4) ParseVorbisComment(block, t, pictures);
                else if (ParseFlacPicture(block) is { } pic) pictures.Add(pic);
            }
            else
            {
                s.Seek(length, SeekOrigin.Current);
            }

            if (last) break;
        }

        if (t.Cover == null) ApplyPictures(pictures, t);
    }

    private static void ParseVorbisComment(byte[] block, Models.Track t, List<(int Type, byte[] Data)> pictures)
    {
        int p = 0;
        if (block.Length < 8) return;

        int vendorLength = ReadInt32Le(block, p);
        p += 4 + vendorLength;
        if (p + 4 > block.Length) return;

        int count = ReadInt32Le(block, p);
        p += 4;
        if (count < 0) return;

        for (int i = 0; i < count && p + 4 <= block.Length; i++)
        {
            int length = ReadInt32Le(block, p);
            p += 4;
            if (length < 0 || p + length > block.Length) return;

            string entry = Normalize(Encoding.UTF8.GetString(block, p, length));
            p += length;

            int eq = entry.IndexOf('=');
            if (eq <= 0) continue;

            string key = entry[..eq].ToUpperInvariant();
            string value = entry[(eq + 1)..];

            switch (key)
            {
                case "TITLE":
                    t.Title = value;
                    break;
                case "ARTIST":
                    t.Artist = value;
                    break;
                case "ALBUM":
                    t.Album = value;
                    break;
                case "LYRICS":
                case "UNSYNCEDLYRICS":
                case "LYRIC":
                    t.Lyrics ??= value;
                    break;
                case "METADATA_BLOCK_PICTURE":
                    try
                    {
                        var raw = Convert.FromBase64String(value);
                        if (ParseFlacPicture(raw) is { } pic) pictures.Add(pic);
                    }
                    catch
                    {
                        // ignore malformed picture
                    }
                    break;
            }
        }
    }

    private static (int Type, byte[] Data)? ParseFlacPicture(byte[] block)
    {
        if (block.Length < 32) return null;

        int p = 0;
        int type = ReadInt32Be(block, p);
        p += 4;

        int mimeLength = ReadInt32Be(block, p);
        p += 4 + mimeLength;

        if (p + 4 > block.Length) return null;
        int descriptionLength = ReadInt32Be(block, p);
        p += 4 + descriptionLength;

        p += 16; // width, height, depth, colors
        if (p + 4 > block.Length) return null;

        int dataLength = ReadInt32Be(block, p);
        p += 4;
        if (dataLength <= 0 || p + dataLength > block.Length) return null;

        var image = new byte[dataLength];
        Buffer.BlockCopy(block, p, image, 0, dataLength);
        return (type, image);
    }

    // --------------------------------------------------------------------- MP4

    private static void ReadMp4(Stream s, Models.Track t)
    {
        var pictures = new List<(int Type, byte[] Data)>();
        ParseAtoms(s, 0, s.Length, 0, t, pictures);
        if (t.Cover == null) ApplyPictures(pictures, t);
    }

    private static void ParseAtoms(Stream s, long start, long end, int depth, Models.Track t, List<(int Type, byte[] Data)> pictures)
    {
        if (depth > 8) return;

        long pos = start;
        var header = new byte[16];

        while (pos + 8 <= end)
        {
            s.Position = pos;
            if (ReadFull(s, header, 8) < 8) return;

            long size = (uint)((header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3]);
            string type = Encoding.Latin1.GetString(header, 4, 4);
            long headerSize = 8;

            if (size == 1)
            {
                if (ReadFull(s, header, 8) < 8) return;
                size = 0;
                for (int i = 0; i < 8; i++) size = (size << 8) | header[i];
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }

            if (size < headerSize || pos + size > end) return;

            long contentStart = pos + headerSize;

            switch (type)
            {
                case "moov":
                case "trak":
                case "mdia":
                case "minf":
                case "stbl":
                case "udta":
                    ParseAtoms(s, contentStart, pos + size, depth + 1, t, pictures);
                    break;
                case "meta":
                    ParseAtoms(s, contentStart + 4, pos + size, depth + 1, t, pictures);
                    break;
                case "ilst":
                    ParseAtoms(s, contentStart, pos + size, depth + 1, t, pictures);
                    break;
                case "©nam":
                case "©ART":
                case "aART":
                case "©alb":
                case "©lyr":
                case "covr":
                    ParseMp4Item(s, contentStart, pos + size, type, t, pictures);
                    break;
            }

            pos += size;
        }
    }

    private static void ParseMp4Item(Stream s, long start, long end, string name, Models.Track t, List<(int Type, byte[] Data)> pictures)
    {
        long pos = start;
        var header = new byte[8];

        while (pos + 8 <= end)
        {
            s.Position = pos;
            if (ReadFull(s, header, 8) < 8) return;

            int size = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            string type = Encoding.Latin1.GetString(header, 4, 4);

            if (size < 8 || pos + size > end) return;

            if (type == "data" && size >= 16)
            {
                var payloadHeader = new byte[8];
                s.Position = pos + 8;
                if (ReadFull(s, payloadHeader, 8) < 8) return;

                int payloadLength = size - 16;

                if (payloadLength > 0 && payloadLength < 32 * 1024 * 1024)
                {
                    var payload = new byte[payloadLength];
                    if (ReadFull(s, payload, payloadLength) == payloadLength)
                    {
                        switch (name)
                        {
                            case "©nam":
                                t.Title = Normalize(Encoding.UTF8.GetString(payload));
                                break;
                            case "©ART":
                            case "aART":
                                t.Artist = Normalize(Encoding.UTF8.GetString(payload));
                                break;
                            case "©alb":
                                t.Album = Normalize(Encoding.UTF8.GetString(payload));
                                break;
                            case "©lyr":
                                t.Lyrics ??= Normalize(Encoding.UTF8.GetString(payload));
                                break;
                            case "covr":
                                pictures.Add((3, payload));
                                break;
                        }
                    }
                }
            }

            pos += size;
        }
    }

    // --------------------------------------------------------------------- WAV

    private static void ReadWav(Stream s, Models.Track t)
    {
        s.Position = 12;
        var header = new byte[8];

        while (ReadFull(s, header, 8) == 8)
        {
            string id = Encoding.ASCII.GetString(header, 0, 4);
            int size = ReadInt32Le(header, 4);

            if (size < 0) return;

            if (id is "id3 " or "ID3 " or "ID32")
            {
                var tag = new byte[Math.Min(size, 48 * 1024 * 1024)];
                int read = ReadFull(s, tag, tag.Length);
                if (read > 10)
                {
                    using var tagStream = new MemoryStream(tag, 0, read);
                    ReadId3Core(tagStream, t);
                }

                if (read < size) s.Seek(size - read, SeekOrigin.Current);
            }
            else if (id == "LIST")
            {
                var list = new byte[Math.Min(size, 1024 * 1024)];
                int read = ReadFull(s, list, list.Length);
                if (read >= 4 && Encoding.ASCII.GetString(list, 0, 4) == "INFO")
                {
                    ParseRiffInfo(list, 4, read, t);
                }
                s.Seek(size - read, SeekOrigin.Current);
                if ((size & 1) == 1) s.Seek(1, SeekOrigin.Current);
                continue;
            }
            else
            {
                s.Seek(size, SeekOrigin.Current);
            }

            if ((size & 1) == 1) s.Seek(1, SeekOrigin.Current);
        }
    }

    private static void ParseRiffInfo(byte[] data, int start, int end, Models.Track t)
    {
        int p = start;
        while (p + 8 <= end)
        {
            string id = Encoding.ASCII.GetString(data, p, 4);
            int size = ReadInt32Le(data, p + 4);
            p += 8;
            if (size <= 0 || p + size > end) return;

            string value = DecodeString(data, p, size, 0);
            p += size + (size & 1);

            switch (id)
            {
                case "INAM":
                    t.Title = value;
                    break;
                case "IART":
                    t.Artist = value;
                    break;
                case "IPRD":
                    t.Album = value;
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private static string? TryReadSidecarLyrics(string path)
    {
        try
        {
            string lrc = Path.ChangeExtension(path, ".lrc");
            if (!File.Exists(lrc))
            {
                string upper = Path.ChangeExtension(path, ".LRC");
                if (!File.Exists(upper)) return null;
                lrc = upper;
            }

            var bytes = File.ReadAllBytes(lrc);
            return DecodeTextFile(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static string DecodeTextFile(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch
        {
            return DecodeString(bytes, 0, bytes.Length, 0);
        }
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        int start = 0;
        int end = value.Length;
        while (start < end && (value[start] == '\0' || value[start] == '\uFEFF' || value[start] == ' ')) start++;
        while (end > start && (value[end - 1] == '\0' || value[end - 1] == '\uFEFF' || value[end - 1] == ' ')) end--;
        return value.Substring(start, end - start);
    }

    private static string DecodeString(byte[] data, int start, int count, int encoding)
    {
        if (count <= 0) return "";

        try
        {
            return encoding switch
            {
                1 => Normalize(Encoding.Unicode.GetString(data, start, count)),
                2 => Normalize(Encoding.BigEndianUnicode.GetString(data, start, count)),
                3 => Normalize(Encoding.UTF8.GetString(data, start, count)),
                _ => DecodeLegacy(data, start, count),
            };
        }
        catch
        {
            return "";
        }
    }

    private static string DecodeLegacy(byte[] data, int start, int count)
    {
        bool highBytes = false;
        for (int i = start; i < start + count; i++)
        {
            if (data[i] >= 0x80) { highBytes = true; break; }
        }

        if (!highBytes)
        {
            return Normalize(Encoding.Latin1.GetString(data, start, count));
        }

        if (LooksLikeGbk(data, start, count))
        {
            try
            {
                return Normalize(Encoding.GetEncoding(936).GetString(data, start, count));
            }
            catch
            {
                // fall through
            }
        }

        return Normalize(Encoding.Latin1.GetString(data, start, count));
    }

    private static bool LooksLikeGbk(byte[] data, int start, int count)
    {
        int i = start;
        int end = start + count;

        while (i < end)
        {
            byte b = data[i];
            if (b == 0) break;
            if (b < 0x80) { i++; continue; }
            if (b < 0x81 || b > 0xFE) return false;
            if (i + 1 >= end) return false;

            byte next = data[i + 1];
            if (next < 0x40 || next == 0x7F || next > 0xFE) return false;
            i += 2;
        }

        return true;
    }

    private static int SkipTerminated(byte[] data, int start, int encoding)
    {
        if (start < 0 || start >= data.Length) return -1;

        if (encoding is 1 or 2)
        {
            for (int i = start; i + 1 < data.Length; i += 2)
            {
                if (data[i] == 0 && data[i + 1] == 0) return i + 2;
            }

            return data.Length;
        }

        for (int i = start; i < data.Length; i++)
        {
            if (data[i] == 0) return i + 1;
        }

        return data.Length;
    }

    private static byte[] Desynchronize(byte[] data)
    {
        var result = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            result.Add(data[i]);
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0x00) i++;
        }

        return result.ToArray();
    }

    private static int SyncSafe(byte[] data, int offset) =>
        ((data[offset] & 0x7F) << 21) | ((data[offset + 1] & 0x7F) << 14) |
        ((data[offset + 2] & 0x7F) << 7) | (data[offset + 3] & 0x7F);

    private static int ReadInt32Be(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static int ReadInt32Le(byte[] data, int offset) =>
        data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

    private static int ReadFull(Stream s, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = s.Read(buffer, total, count - total);
            if (read <= 0) break;
            total += read;
        }

        return total;
    }
}
