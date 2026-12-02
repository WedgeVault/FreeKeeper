using System.Text.Json;

namespace FreeKeeper.App.Services;

/// <summary>Per-user preferences in %APPDATA%\FreeKeeper\settings.json.</summary>
public sealed class Settings
{
    public List<string>? CheckedRules { get; set; }
    public DateTime? LastClean { get; set; }
    public long LastCleanBytes { get; set; }
    public long TotalCleanedBytes { get; set; }
    public bool ShowMicrosoftTasks { get; set; }
    public bool SkipCleanConfirm { get; set; }
    public string? Theme { get; set; }
    public List<string>? RegistryChecks { get; set; }
    public List<string>? RegistryIgnore { get; set; }
    public List<string>? SnapshotRoots { get; set; }
    public List<string>? CookieKeep { get; set; }
    public bool UseWinApp2 { get; set; } = true;
    public List<string>? UpdateIgnore { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    public int? LastUpdateCount { get; set; }

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeKeeper", "settings.json");

    public static Settings Current { get; } = Load();

    static Settings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
