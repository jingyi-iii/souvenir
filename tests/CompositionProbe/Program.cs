using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.FileProperties;

if (args.Length > 0 && args[0] == "short")
{
    string dir = Path.Combine(Path.GetTempPath(), "souvenir-short");
    Directory.CreateDirectory(dir);
    var paths = new List<string>();
    for (int i = 0; i < 10; i++)
    {
        string p2 = Path.Combine(dir, $"s{i}.png");
        using var b2 = new Bitmap(640, 360);
        using var g2 = Graphics.FromImage(b2);
        g2.Clear(Color.FromArgb(20, 20, 30));
        using var f2 = new Font("Arial", 72, FontStyle.Bold, GraphicsUnit.Pixel);
        g2.DrawString(i.ToString(), f2, Brushes.White, 40, 100 + i * 8);
        b2.Save(p2, ImageFormat.Png);
        paths.Add(p2);
    }

    var comp3 = new MediaComposition();
    foreach (var p3 in paths)
    {
        var f3 = await StorageFile.GetFileFromPathAsync(p3);
        comp3.Clips.Add(await MediaClip.CreateFromImageFileAsync(f3, TimeSpan.FromSeconds(0.06)));
    }
    Console.WriteLine($"short composition duration: {comp3.Duration}");

    string outDir = Path.Combine(Path.GetTempPath(), "souvenir-short");
    var folder3 = await StorageFolder.GetFolderFromPathAsync(outDir);
    var out3 = await folder3.CreateFileAsync("short.mp4", CreationCollisionOption.ReplaceExisting);
    var res3 = await comp3.RenderToFileAsync(out3, MediaTrimmingPreference.Precise, MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p));
    Console.WriteLine($"short render: {res3} -> {out3.Path} {new FileInfo(out3.Path).Length}");
    return 0;
}
if (args.Length > 0 && args[0] == "frame")
{
    var vf2 = await StorageFile.GetFileFromPathAsync(args[1]);
    var clip2 = await MediaClip.CreateFromFileAsync(vf2);
    var comp2 = new MediaComposition();
    comp2.Clips.Add(clip2);
    using var frame = await comp2.GetThumbnailAsync(TimeSpan.FromSeconds(double.Parse(args[3])), 1920, 1080, VideoFramePrecision.NearestFrame);
    using var frameIn = frame.AsStream();
    using var frameOut = File.Create(args[2]);
    await frameIn.CopyToAsync(frameOut);
    Console.WriteLine($"frame saved: {args[2]} ({new FileInfo(args[2]).Length} bytes)");
    return 0;
}
if (args.Length > 0 && args[0] == "thumb")
{
    var vf = await StorageFile.GetFileFromPathAsync(args[1]);
    using var thumb = await vf.GetThumbnailAsync(ThumbnailMode.VideosView, 1600, ThumbnailOptions.UseCurrentScale);
    using var input = thumb.AsStream();
    using var copyStream = File.Create(args[2]);
    await input.CopyToAsync(copyStream);
    Console.WriteLine($"thumb saved: {args[2]} ({new FileInfo(args[2]).Length} bytes)");
    return 0;
}

string work = Path.Combine(Path.GetTempPath(), "souvenir-probe");
Directory.CreateDirectory(work);

string audioPath = @"C:\Users\linji\Documents\ai_workspace\Souvenir\demo\01 夜航.wav";
if (!File.Exists(audioPath))
{
    Console.WriteLine("audio missing");
    return 1;
}

string[] colors = { "#12203A", "#2B4E6E" };
var images = new List<string>();

for (int i = 0; i < colors.Length; i++)
{
    string path = Path.Combine(work, $"frame{i}.png");
    using var bmp = new Bitmap(1280, 720);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.HighQuality;
    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
    using var brush = new SolidBrush(ColorTranslator.FromHtml(colors[i]));
    g.FillRectangle(brush, 0, 0, 1280, 720);
    using var font = new Font("Microsoft YaHei UI", 64, FontStyle.Bold, GraphicsUnit.Pixel);
    g.DrawString($"frame {i}", font, Brushes.White, 100, 300);
    bmp.Save(path, ImageFormat.Png);
    images.Add(path);
}

Console.WriteLine($"frames: {string.Join(", ", images)}");

var composition = new MediaComposition();

foreach (var image in images)
{
    var file = await StorageFile.GetFileFromPathAsync(image);
    var clip = await MediaClip.CreateFromImageFileAsync(file, TimeSpan.FromSeconds(3));
    composition.Clips.Add(clip);
}

Console.WriteLine($"composition duration: {composition.Duration}");

var audioFile = await StorageFile.GetFileFromPathAsync(audioPath);
var audio = await BackgroundAudioTrack.CreateFromFileAsync(audioFile);
audio.TrimTimeFromStart = TimeSpan.FromSeconds(2);
audio.TrimTimeFromEnd = TimeSpan.FromSeconds(40); // 52s total, keep ~10s
audio.Volume = 0.9;
composition.BackgroundAudioTracks.Add(audio);

string output = Path.Combine(work, "probe.mp4");
if (File.Exists(output)) File.Delete(output);

var folder = await StorageFolder.GetFolderFromPathAsync(work);
var outFile = await folder.CreateFileAsync("probe.mp4", CreationCollisionOption.ReplaceExisting);

try
{
    var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
    var result = await composition.RenderToFileAsync(outFile, MediaTrimmingPreference.Precise, profile);
    Console.WriteLine($"render result: {result}");
}
catch (Exception ex)
{
    Console.WriteLine($"render threw: {ex.GetType().Name}: {ex.Message}");
    return 2;
}

var info = new FileInfo(output);
Console.WriteLine($"output: {output} exists={info.Exists} size={info.Length}");
return 0;
