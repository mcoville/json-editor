namespace JsonEditor.Core;

/// <summary>Persisted user settings (stored in %APPDATA%\JsonEditor\settings.json).</summary>
public sealed class AppSettings
{
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>"Dark" (default) or "Light".</summary>
    public string Theme { get; set; } = ThemeNames.Dark;

    /// <summary>UI font size (tree + text views), in points.</summary>
    public double FontSize { get; set; } = 13;

    public List<string> RecentFiles { get; set; } = [];
}

public static class ThemeNames
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    public static bool IsLight(string? theme) =>
        string.Equals(theme, Light, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? theme) =>
        IsLight(theme) ? Light : Dark;
}