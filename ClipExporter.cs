using Souvenir.Models;
using Souvenir.Services;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using Windows.Media.Editing;
using Windows.Media.Transcoding;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Souvenir;

/// <summary>
/// Renders a short "focus clip" video: album art + scrolling lyrics for a chosen
/// time range of the current track, muxed with the matching audio segment.
/// </summary>
internal sealed class LosslessClipResult
{
    public string Path { get; init; } = "";
    public int SampleRate { get; init; }
    public int BitsPerSample { get; init; }
}

internal enum ClipExportPreset
{
    Standard,
    High,
    Lossless,
}

internal static class ClipExporter
{
    private const int FrameWidth = 1920;
    private const int FrameHeight = 1080;
    // Media Foundation's AAC encoder tops out at 320 kbps; the 40 Mbps video
    // target is where the 1080p H.264 picture stopped improving in measurements.
    internal const uint HighVideoBitrate = 40_000_000;
    internal const uint HighAudioBitrate = 320_000;
    private const uint HighAudioSampleRate = 48_000;

    public static async Task<string> RenderAsync(
        Track track,
        TimeSpan totalDuration,
        TimeSpan start,
        TimeSpan end,
        string outputDirectory,
        Action<string>? report = null,
        PeqSettings? peq = null,
        double audioFadeSeconds = 0,
        ClipExportPreset preset = ClipExportPreset.Standard)
    {
        if (preset == ClipExportPreset.Lossless)
        {
            throw new ArgumentException("Lossless clips use RenderLosslessAsync.", nameof(preset));
        }

        var states = BuildStates(track, start, end);

        string tempDir = Path.Combine(Path.GetTempPath(), "souvenir-clip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var syncContext = SynchronizationContext.Current;

        void Report(string text)
        {
            if (report == null) return;
            if (syncContext != null && SynchronizationContext.Current != syncContext)
            {
                syncContext.Post(_ => report(text), null);
            }
            else
            {
                report(text);
            }
        }

        try
        {
            var framePaths = new List<string>(states.Count);
            for (int i = 0; i < states.Count; i++)
            {
                framePaths.Add(Path.Combine(tempDir, $"frame{i:00}.png"));
            }

            Report("正在绘制画面…");

            // GDI+ drawing and PNG encoding are CPU-bound; keep them off the UI thread
            // so the window stays responsive while the clip is being prepared.
            await Task.Run(() =>
            {
                using var cover = LoadCover(track);
                for (int i = 0; i < states.Count; i++)
                {
                    RenderFrame(track, cover, states, i, framePaths[i]);
                    Report($"正在绘制画面 {i + 1}/{states.Count}…");
                }
            });

            Report(preset == ClipExportPreset.High ? "正在合成高清视频…" : "正在合成视频…");

            var composition = new MediaComposition();
            for (int i = 0; i < states.Count; i++)
            {
                var file = await StorageFile.GetFileFromPathAsync(framePaths[i]);
                var clip = await MediaClip.CreateFromImageFileAsync(file, states[i].Duration);
                composition.Clips.Add(clip);
            }

            string audioPath = track.FilePath;
            TimeSpan audioTrimStart = start;
            TimeSpan audioTrimEnd = totalDuration - end;

            bool eqActive = peq is { Enabled: true } && peq.HasActiveGain;
            bool audioFade = audioFadeSeconds > 0;
            if (eqActive || audioFade)
            {
                Report(eqActive && audioFade
                    ? "正在应用均衡器与声音淡入淡出…"
                    : eqActive ? "正在应用均衡器…" : "正在处理声音淡入淡出…");
                string processed = Path.Combine(tempDir, "audio-processed.wav");
                await Task.Run(() => PeqRenderer.RenderSegment(
                    track.FilePath, start, end, peq, processed, audioFadeSeconds));
                audioPath = processed;
                audioTrimStart = TimeSpan.Zero;
                audioTrimEnd = TimeSpan.Zero;
            }

            var audioFile = await StorageFile.GetFileFromPathAsync(audioPath);
            var audio = await BackgroundAudioTrack.CreateFromFileAsync(audioFile);
            audio.TrimTimeFromStart = audioTrimStart;
            audio.TrimTimeFromEnd = audioTrimEnd;
            composition.BackgroundAudioTracks.Add(audio);

            Directory.CreateDirectory(outputDirectory);
            string safeTitle = Sanitize(track.Title);
            string fileName = preset == ClipExportPreset.High
                ? $"{safeTitle} {Format(start)}-{Format(end)} 高清.mp4"
                : $"{safeTitle} {Format(start)}-{Format(end)}.mp4";
            string outputPath = Path.Combine(outputDirectory, fileName);

            var folder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outputFile = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Video.FrameRate.Numerator = 30;
            profile.Video.FrameRate.Denominator = 1;
            if (preset == ClipExportPreset.High)
            {
                profile.Video.Bitrate = HighVideoBitrate;
                profile.Audio.Bitrate = HighAudioBitrate;
                profile.Audio.SampleRate = HighAudioSampleRate;
                profile.Audio.ChannelCount = 2;
            }

            var result = await composition.RenderToFileAsync(outputFile, MediaTrimmingPreference.Precise, profile);
            if (result != TranscodeFailureReason.None)
            {
                throw new InvalidOperationException($"渲染失败：{result}");
            }

            return outputPath;
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, true);
            }
            catch
            {
                // best effort
            }
        }
    }

    /// <summary>
    /// Renders the same H.264 video to a temporary MP4, then replaces its AAC track with a
    /// lossless FLAC track (libFLAC) and re-muxes video + audio into a Matroska .mkv file.
    /// </summary>
    public static async Task<LosslessClipResult> RenderLosslessAsync(
        Track track,
        TimeSpan totalDuration,
        TimeSpan start,
        TimeSpan end,
        string outputDirectory,
        Action<string>? report = null,
        PeqSettings? peq = null,
        double audioFadeSeconds = 0)
    {
        string workDir = Path.Combine(Path.GetTempPath(), "souvenir-lossless-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            string videoMp4 = await RenderAsync(track, totalDuration, start, end, workDir, report, peq);

            report?.Invoke("正在编码无损音轨…");
            var audio = await Task.Run(() =>
            {
                using var source = new LosslessAudioSource(track.FilePath, start, end, peq, audioFadeSeconds);
                var flac = FlacEncoder.Encode(source.Provider, source.TotalFrames, source.BitsPerSample);
                return (Flac: flac, SampleRate: source.SampleRate, Channels: source.Channels,
                    BitsPerSample: source.BitsPerSample, TotalFrames: source.TotalFrames);
            });

            long encodedFrames = 0;
            foreach (int n in audio.Flac.FrameSamples) encodedFrames += n;
            if (encodedFrames != audio.TotalFrames)
            {
                throw new InvalidOperationException("FLAC sample count does not match the requested clip length.");
            }

            report?.Invoke("正在封装 MKV…");
            var video = Mp4VideoReader.Read(videoMp4);

            Directory.CreateDirectory(outputDirectory);
            string safeTitle = Sanitize(track.Title);
            string fileName = $"{safeTitle} {Format(start)}-{Format(end)} 无损.mkv";
            string outputPath = Path.Combine(outputDirectory, fileName);

            await Task.Run(() => MkvWriter.Write(
                outputPath, video.AvcConfig, video.Packets, FrameWidth, FrameHeight,
                audio.Flac, audio.SampleRate, audio.Channels, audio.BitsPerSample,
                video.DurationMs, track.Title, track.Artist));

            return new LosslessClipResult
            {
                Path = outputPath,
                SampleRate = audio.SampleRate,
                BitsPerSample = audio.BitsPerSample,
            };
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                // best effort
            }
        }
    }
    private sealed class FrameState
    {
        public TimeSpan Duration { get; init; }
        public int ActiveLine { get; init; }
        public double Anchor { get; init; }
    }

    private const double TransitionSeconds = 0.50;

    private static List<FrameState> BuildStates(Track track, TimeSpan start, TimeSpan end)
    {
        var lines = LrcParser.Parse(track.Lyrics, out bool timed).Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        var states = new List<FrameState>();

        double startSeconds = start.TotalSeconds;
        double endSeconds = end.TotalSeconds;

        if (!timed || lines.Count == 0 || endSeconds <= startSeconds)
        {
            states.Add(new FrameState { Duration = end - start, ActiveLine = -1, Anchor = 0 });
            return states;
        }

        int ActiveAt(double seconds)
        {
            int active = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Time.TotalSeconds <= seconds) active = i;
                else break;
            }
            return active;
        }

        int active = ActiveAt(startSeconds);
        double anchor = active >= 0 ? active : 0;
        double cursor = startSeconds;

        var events = new List<(double Time, int Index)>();
        for (int i = 0; i < lines.Count; i++)
        {
            double time = lines[i].Time.TotalSeconds;
            if (time > startSeconds && time < endSeconds) events.Add((time, i));
        }

        for (int e = 0; e < events.Count; e++)
        {
            var (time, index) = events[e];

            if (time > cursor)
            {
                states.Add(new FrameState { Duration = Seconds(time - cursor), ActiveLine = active, Anchor = anchor });
            }

            double transitionEnd = Math.Min(time + TransitionSeconds, endSeconds);
            if (e + 1 < events.Count) transitionEnd = Math.Min(transitionEnd, events[e + 1].Time);
            double length = transitionEnd - time;

            if (length > 0.02)
            {
                const int frames = 15;
                double step = length / frames;
                for (int i = 1; i <= frames; i++)
                {
                    double p = (double)i / frames;
                    double eased = 1 - Math.Pow(1 - p, 3);
                    states.Add(new FrameState
                    {
                        Duration = Seconds(Math.Max(0.02, step)),
                        ActiveLine = index,
                        Anchor = anchor + (index - anchor) * eased,
                    });
                }
            }
            else
            {
                states.Add(new FrameState { Duration = Seconds(Math.Max(0.02, time - cursor)), ActiveLine = index, Anchor = index });
            }

            anchor = index;
            active = index;
            cursor = transitionEnd;
        }

        if (endSeconds > cursor)
        {
            states.Add(new FrameState { Duration = Seconds(endSeconds - cursor), ActiveLine = active, Anchor = anchor });
        }

        if (states.Count == 0)
        {
            states.Add(new FrameState { Duration = end - start, ActiveLine = -1, Anchor = 0 });
        }

        return states;
    }

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(Math.Max(0.02, value));
    /// <summary>Renders a single still frame (used for the panel preview) as PNG bytes.</summary>
    public static byte[] RenderStill(Track track, TimeSpan at)
    {
        var states = BuildStates(track, at, at + TimeSpan.FromSeconds(1));
        using var cover = LoadCover(track);
        using var bitmap = DrawFrame(track, cover, states, 0);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>Renders a still and scales it down for the souvenir shelf's 16:9 thumbnail.</summary>
    public static byte[] RenderThumbnail(Track track, TimeSpan at, int width = 640)
    {
        byte[] png = RenderStill(track, at);
        using var source = new MemoryStream(png);
        using var full = new Bitmap(source);
        int height = Math.Max(1, (int)Math.Round(width * (double)full.Height / full.Width));
        using var thumb = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(full, new Rectangle(0, 0, width, height));
        }

        using var output = new MemoryStream();
        thumb.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    private static void RenderFrame(Track track, Image? cover, List<FrameState> states, int index, string path)
    {
        using var bitmap = DrawFrame(track, cover, states, index);
        bitmap.Save(path, ImageFormat.Png);
    }

    private static Bitmap DrawFrame(Track track, Image? cover, List<FrameState> states, int index)
    {
        var bitmap = new Bitmap(FrameWidth, FrameHeight, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        DrawBackdrop(g, cover);

        const int cardLeft = 140;
        const int cardTop = 150;
        const int cardSize = 660;

        DrawCoverCard(g, cover, cardLeft, cardTop, cardSize);
        DrawTrackInfo(g, track, cardLeft, cardTop + cardSize + 44);
        DrawLyrics(g, track, states[index].ActiveLine, states[index].Anchor);

        using var watermarkFont = new Font("Microsoft YaHei UI", 20, FontStyle.Bold, GraphicsUnit.Pixel);
        using var watermarkBrush = new SolidBrush(Color.FromArgb(110, 255, 255, 255));
        g.DrawString("SOUVENIR MUSIC", watermarkFont, watermarkBrush, 142, 72, SpacedFormat());

        return bitmap;
    }
    private static void DrawBackdrop(Graphics g, Image? cover)
    {
        if (cover != null)
        {
            using var small = new Bitmap(64, 36);
            using (var sg = Graphics.FromImage(small))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                DrawCoverFill(sg, cover, new Rectangle(0, 0, 64, 36));
            }

            g.DrawImage(small, new Rectangle(0, 0, FrameWidth, FrameHeight));
        }
        else
        {
            using var brush = new LinearGradientBrush(
                new Rectangle(0, 0, FrameWidth, FrameHeight),
                Color.FromArgb(255, 22, 22, 30),
                Color.FromArgb(255, 8, 8, 12),
                LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(brush, 0, 0, FrameWidth, FrameHeight);
        }

        using var scrim = new LinearGradientBrush(
            new Rectangle(0, 0, FrameWidth, FrameHeight),
            Color.FromArgb(225, 0, 0, 0),
            Color.FromArgb(250, 0, 0, 0),
            LinearGradientMode.ForwardDiagonal);
        g.FillRectangle(scrim, 0, 0, FrameWidth, FrameHeight);
    }

    private static void DrawCoverCard(Graphics g, Image? cover, int left, int top, int size)
    {
        int radius = 28;
        using var path = RoundedRect(new Rectangle(left, top, size, size), radius);

        if (cover != null)
        {
            var state = g.Save();
            g.SetClip(path);
            DrawCoverFill(g, cover, new Rectangle(left, top, size, size));
            g.Restore(state);
        }
        else
        {
            using var fill = new LinearGradientBrush(
                new Rectangle(left, top, size, size),
                Color.FromArgb(255, 32, 32, 40),
                Color.FromArgb(255, 14, 14, 18),
                LinearGradientMode.ForwardDiagonal);
            g.FillPath(fill, path);

            using var noteFont = new Font("Segoe UI Symbol", 96, FontStyle.Regular, GraphicsUnit.Pixel);
            using var noteBrush = new SolidBrush(Color.FromArgb(60, 255, 255, 255));
            var text = "♪";
            var measure = g.MeasureString(text, noteFont);
            g.DrawString(text, noteFont, noteBrush,
                left + (size - measure.Width) / 2,
                top + (size - measure.Height) / 2);
        }

        using var border = new Pen(Color.FromArgb(40, 255, 255, 255), 2);
        g.DrawPath(border, path);
    }

    private static void DrawTrackInfo(Graphics g, Track track, int left, int top)
    {
        using var titleFont = new Font("Microsoft YaHei UI", 52, FontStyle.Bold, GraphicsUnit.Pixel);
        using var artistFont = new Font("Microsoft YaHei UI", 32, FontStyle.Regular, GraphicsUnit.Pixel);
        using var albumFont = new Font("Microsoft YaHei UI", 26, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
        using var muted = new SolidBrush(Color.FromArgb(165, 255, 255, 255));
        using var faint = new SolidBrush(Color.FromArgb(110, 255, 255, 255));

        g.DrawString(track.Title, titleFont, white, left, top);

        if (!string.IsNullOrWhiteSpace(track.Artist))
        {
            g.DrawString(track.Artist, artistFont, muted, left, top + 72);
        }

        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            g.DrawString(track.Album, albumFont, faint, left, top + 122);
        }
    }

    private const float LyricsCenterY = 540f;
    private const float LyricsLeft = 880f;
    private const float LyricsWidth = 900f;
    private const float LyricsRowHeight = 64f;
    private const float LyricsLineGap = 36f;
    private const float LyricsBandTop = 150f;
    private const float LyricsBandBottom = 930f;
    private const float LyricsFadeHeight = 70f;

    private sealed class LyricLayout
    {
        public List<string> Lines { get; } = new();
        public List<string[]> Rows { get; } = new();
        public List<float> Top { get; } = new();
        public List<float> Slot { get; } = new();
    }

    private static readonly object LayoutGate = new();
    private static LyricLayout? _layoutCache;
    private static string? _layoutCacheKey;

    /// <summary>
    /// Wraps each lyric line to the column width and computes its vertical slot.
    /// Lines are wrapped with the active (largest) font so the row breaks are fixed
    /// whether the line is highlighted or not; a slot is one row (100 px) per row plus
    /// one gap, which keeps the old single-line rhythm for ordinary lines.
    /// </summary>
    private static LyricLayout GetLyricLayout(Graphics g, Track track, Font measureFont)
    {
        string lyrics = track.Lyrics ?? string.Empty;

        lock (LayoutGate)
        {
            if (_layoutCache != null && _layoutCacheKey == lyrics) return _layoutCache;
        }

        var lines = LrcParser.Parse(lyrics, out _)
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .Select(l => l.Text)
            .ToList();

        var layout = new LyricLayout();
        float top = 0;

        foreach (var line in lines)
        {
            var rows = WrapToRows(g, line, measureFont, LyricsWidth).ToArray();
            float slot = rows.Length * LyricsRowHeight + LyricsLineGap;

            layout.Lines.Add(line);
            layout.Rows.Add(rows);
            layout.Top.Add(top);
            layout.Slot.Add(slot);
            top += slot;
        }

        lock (LayoutGate)
        {
            _layoutCache = layout;
            _layoutCacheKey = lyrics;
        }

        return layout;
    }

    private static List<string> WrapToRows(Graphics g, string text, Font font, float maxWidth)
    {
        var rows = new List<string>();
        var current = new StringBuilder();

        foreach (char ch in text)
        {
            current.Append(ch);
            if (current.Length == 1 || g.MeasureString(current.ToString(), font).Width <= maxWidth) continue;

            string candidate = current.ToString();
            int breakAt = candidate.LastIndexOf(' ');

            if (breakAt > 0)
            {
                rows.Add(candidate[..breakAt].TrimEnd());
                current.Clear();
                current.Append(candidate[(breakAt + 1)..].TrimStart());
            }
            else
            {
                current.Length--;
                rows.Add(current.ToString().TrimEnd());
                current.Clear();
                current.Append(ch);
            }
        }

        if (current.Length > 0) rows.Add(current.ToString().TrimEnd());
        if (rows.Count == 0) rows.Add(text);
        return rows;
    }

    private static void DrawLyrics(Graphics g, Track track, int activeLine, double anchor)
    {
        using var activeFont = new Font("Microsoft YaHei UI", 54, FontStyle.Bold, GraphicsUnit.Pixel);
        using var normalFont = new Font("Microsoft YaHei UI", 42, FontStyle.Regular, GraphicsUnit.Pixel);

        var layout = GetLyricLayout(g, track, activeFont);
        int count = layout.Lines.Count;
        if (count == 0) return;

        using var rowFormat = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None,
        };

        int centerIndex = (int)Math.Round(anchor);
        int from = Math.Clamp((int)Math.Floor(anchor), 0, count - 1);
        int to = Math.Clamp(from + 1, 0, count - 1);
        float fraction = (float)Math.Clamp(anchor - from, 0, 1);

        float ScrollFor(int index) => LyricsCenterY - (layout.Top[index] + layout.Slot[index] / 2f);
        float scrollFrom = ScrollFor(from);
        float scroll = scrollFrom + (ScrollFor(to) - scrollFrom) * fraction;

        // Keep the column inside a fixed top/bottom margin instead of letting the
        // wrapped blocks run wall to wall; lines fade out as they near the edge.
        var clip = new RectangleF(LyricsLeft - 40f, LyricsBandTop, LyricsWidth + 80f, LyricsBandBottom - LyricsBandTop);
        var state = g.Save();
        g.SetClip(clip, CombineMode.Intersect);

        try
        {
            for (int i = centerIndex - 4; i <= centerIndex + 4; i++)
            {
                if (i < 0 || i >= count) continue;

                bool active = i == activeLine;
                int distance = Math.Abs(i - centerIndex);
                var font = active ? activeFont : normalFont;
                var rows = layout.Rows[i];
                float blockTop = layout.Top[i] + scroll + (layout.Slot[i] - rows.Length * LyricsRowHeight) / 2f;
                float blockBottom = blockTop + rows.Length * LyricsRowHeight;

                // Draw only blocks that fit inside the safe band, fading them as they
                // approach its edges (no glyphs are cut by a hard clip).
                float clearance = Math.Min(blockTop - LyricsBandTop, LyricsBandBottom - blockBottom);
                if (clearance <= 0) continue;

                float fade = Math.Clamp(clearance / LyricsFadeHeight, 0f, 1f);
                int alpha = active ? 255 : distance <= 1 ? 115 : 62;
                alpha = (int)(alpha * fade);
                if (alpha <= 3) continue;

                using var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
                for (int r = 0; r < rows.Length; r++)
                {
                    var rect = new RectangleF(LyricsLeft, blockTop + r * LyricsRowHeight, LyricsWidth, LyricsRowHeight);
                    g.DrawString(rows[r], font, brush, rect, rowFormat);
                }
            }
        }
        finally
        {
            g.Restore(state);
        }
    }
    private static void DrawCoverFill(Graphics g, Image cover, Rectangle target)
    {
        float scale = Math.Max((float)target.Width / cover.Width, (float)target.Height / cover.Height);
        int drawWidth = (int)Math.Ceiling(cover.Width * scale);
        int drawHeight = (int)Math.Ceiling(cover.Height * scale);
        int drawX = target.X + (target.Width - drawWidth) / 2;
        int drawY = target.Y + (target.Height - drawHeight) / 2;
        g.DrawImage(cover, new Rectangle(drawX, drawY, drawWidth, drawHeight));
    }

    private static GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static StringFormat SpacedFormat()
    {
        return new StringFormat(StringFormatFlags.NoWrap);
    }

    private static Image? LoadCover(Track track)
    {
        if (track.Cover is not { Length: > 0 }) return null;

        try
        {
            var stream = new MemoryStream(track.Cover);
            return Image.FromStream(stream);
        }
        catch
        {
            return null;
        }
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        string result = new string(chars).Trim();
        return string.IsNullOrEmpty(result) ? "clip" : result;
    }

    private static string Format(TimeSpan time) =>
        $"{(int)time.TotalMinutes:00}-{time.Seconds:00}";
}
