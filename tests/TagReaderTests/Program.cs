using Souvenir.Services;
using System.Text;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

string fixtures = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures");

fixtures = Path.GetFullPath(fixtures);

int failures = 0;

void Check(string label, bool ok, string detail)
{
    Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {label}: {detail}");
    if (!ok) failures++;
}

foreach (string file in Directory.GetFiles(fixtures).Where(TagReader.IsSupported).OrderBy(f => f))
{
    var track = TagReader.Read(file);
    Console.WriteLine($"--- {Path.GetFileName(file)}");
    Console.WriteLine($"    title  = [{track.Title}]");
    Console.WriteLine($"    artist = [{track.Artist}]");
    Console.WriteLine($"    album  = [{track.Album}]");
    Console.WriteLine($"    cover  = {(track.Cover == null ? "none" : track.Cover.Length + " bytes")}");
    Console.WriteLine($"    lyrics = {(track.Lyrics == null ? "none" : track.Lyrics.Replace("\n", " / "))}");

    string ext = Path.GetExtension(file).ToLowerInvariant();
    if (ext is ".mp3" or ".flac" or ".m4a")
    {
        Check("title", track.Title == "测试曲目", track.Title);
        Check("artist", track.Artist == "测试歌手", track.Artist);
        Check("album", track.Album == "测试专辑", track.Album);
        Check("cover", track.Cover is { Length: > 40 } c && c[0] == 0x89 && c[1] == 0x50, track.Cover?.Length.ToString() ?? "none");
        Check("lyrics", track.Lyrics?.Contains("第二行") == true, track.Lyrics?.Length.ToString() ?? "none");
    }
}

Console.WriteLine("--- LRC parsing");
var timed = LrcParser.Parse("[ar:测试]\n[00:01.20]第一句\n[00:03.50][00:07.00]重复句\n[00:12]无小数", out bool isTimed);
Check("timed flag", isTimed, isTimed.ToString());
Check("timed count", timed.Count == 4, timed.Count.ToString());
Check("timed first", timed.Count > 0 && Math.Abs(timed[0].Time.TotalSeconds - 1.2) < 0.01, timed.Count > 0 ? timed[0].Time.ToString() : "-");
Check("duplicate stamp", timed.Count(l => l.Text == "重复句") == 2, timed.Count(l => l.Text == "重复句").ToString());

var plain = LrcParser.Parse("第一行\n第二行\n第三行", out bool plainTimed);
Check("plain untimed", !plainTimed && plain.Count == 3, $"{plain.Count} lines, timed={plainTimed}");

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURE(S)");
return failures == 0 ? 0 : 1;
