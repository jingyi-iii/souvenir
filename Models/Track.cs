namespace Souvenir.Models;

public sealed partial class Track
{
    public string FilePath { get; init; } = "";

    public string Title { get; set; } = "";

    public string Artist { get; set; } = "";

    public string Album { get; set; } = "";

    public byte[]? Cover { get; set; }

    public string? Lyrics { get; set; }

    /// <summary>1-based position in the loaded playlist.</summary>
    public int Number { get; set; }

    public string NumberText => Number.ToString();

    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? "未知艺术家" : Artist;

    public string FileName => Path.GetFileName(FilePath);
}
