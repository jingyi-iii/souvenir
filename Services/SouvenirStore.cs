using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Souvenir.Services;

/// <summary>
/// A moment the user kept: the exported clip plus the facts that let the shelf show it again.
/// Stored in %LOCALAPPDATA%\Souvenir\souvenirs\souvenirs.json.
/// </summary>
public sealed class SouvenirItem
{
    public string Id { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string ThumbnailPath { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string LyricLine { get; set; } = "";
    public string AudioQualityText { get; set; } = "";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    [JsonIgnore] public ImageSource? Thumbnail { get; set; }

    [JsonIgnore] public Visibility QualityVisibility =>
        string.IsNullOrEmpty(AudioQualityText) ? Visibility.Collapsed : Visibility.Visible;

    [JsonIgnore] public string CaptionText => string.IsNullOrWhiteSpace(LyricLine) ? Title : LyricLine;

    [JsonIgnore] public string MetaText => string.IsNullOrWhiteSpace(Artist)
        ? $"{LengthText} · {DateText}"
        : $"{Title} · {LengthText} · {DateText}";

    [JsonIgnore] public string LengthText
    {
        get
        {
            var span = TimeSpan.FromSeconds(Math.Max(0, EndSeconds - StartSeconds));
            return $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }
    }

    public override string ToString() => $"{Title} — {CaptionText}";

    [JsonIgnore] public string DateText
    {
        get
        {
            var local = CreatedAt.LocalDateTime;
            return local.Year == DateTime.Now.Year ? $"{local.Month}月{local.Day}日" : $"{local.Year}年{local.Month}月{local.Day}日";
        }
    }
}

public static class SouvenirStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Souvenir", "souvenirs");

    public static string FilePath => Path.Combine(RootDirectory, "souvenirs.json");

    public static string ThumbnailDirectory => Path.Combine(RootDirectory, "thumbs");

    public static List<SouvenirItem> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var items = JsonSerializer.Deserialize<List<SouvenirItem>>(File.ReadAllText(FilePath), Options);
                if (items != null)
                {
                    return items.OrderByDescending(i => i.CreatedAt).ToList();
                }
            }
        }
        catch
        {
            // a corrupt shelf file must never stop the app from starting
        }

        return new List<SouvenirItem>();
    }

    public static void Save(IEnumerable<SouvenirItem> items)
    {
        try
        {
            Directory.CreateDirectory(RootDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(items.ToList(), Options));
        }
        catch
        {
            // keeping the shelf is best effort
        }
    }
}

/// <summary>A month bucket on the souvenir shelf, shown as a sticky group header.</summary>
public sealed class SouvenirGroup : ObservableCollection<SouvenirItem>
{
    public SouvenirGroup(string name, IEnumerable<SouvenirItem> items) : base(items)
    {
        Name = name;
    }

    public string Name { get; }

    public string CountText => $"{Count} 件";
}
