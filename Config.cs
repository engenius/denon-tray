using System.Text.Json;

namespace DenonTray;

// Persisted to %APPDATA%\DenonTray\config.json; safe to hand-edit.
sealed class Config
{
    public string? Host { get; set; }
    public string? Name { get; set; }          // display name of the chosen receiver
    public string? Udn { get; set; }           // stable UPnP uuid, used to re-find it after an IP change
    public double VolumeLimit { get; set; } = 75;
    public bool LimiterEnabled { get; set; } = true;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DenonTray");

    public static string FilePath => Path.Combine(Dir, "config.json");

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), JsonOptions) ?? new Config();
        }
        catch
        {
            // unreadable/corrupt config falls back to discovery
        }
        return new Config();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // non-fatal: app still works for this session
        }
    }
}
