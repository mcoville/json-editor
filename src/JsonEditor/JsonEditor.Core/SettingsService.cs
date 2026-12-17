using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JsonEditor.Core;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON under %APPDATA%\JsonEditor.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }

    public SettingsService(string? settingsDirectory = null)
    {
        SettingsDirectory = settingsDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "JsonEditor");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
    }

    /// <summary>Loads settings. Missing or corrupt files fall back to defaults (never throws).</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return new AppSettings();

            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    /// <summary>Saves settings atomically (write temp file, then replace). Never throws.</summary>
    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch (Exception)
        {
            // Best-effort persistence; a settings failure should not crash the app.
        }
    }
}