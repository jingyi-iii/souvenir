using System.Text.Json;

namespace Souvenir.Services;

/// <summary>What Souvenir remembers between launches: the last folder, track, position and export choices.</summary>
public sealed class AppState
{
    public string? LastFolder { get; set; }
    public string? LastTrackPath { get; set; }
    public double PositionSeconds { get; set; }
    public bool LosslessExport { get; set; }
    public bool HighExport { get; set; }
    public bool AudioFade { get; set; }
}

public static class AppStateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Souvenir", "state.json");

    public static AppState Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath), Options);
                if (state != null) return state;
            }
        }
        catch
        {
            // a corrupt state file must never stop the app from starting
        }

        return new AppState();
    }

    public static void Save(AppState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(state, Options));
        }
        catch
        {
            // remembering is best effort
        }
    }
}
