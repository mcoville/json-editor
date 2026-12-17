using System.IO;
using System.Windows;
using JsonEditor.Core;

namespace JsonEditor;

/// <summary>Application entry point: owns settings, theme switching, and lifecycle.</summary>
public partial class App : Application
{
    public static SettingsService Settings { get; private set; } = new();
    public static AppSettings CurrentSettings { get; private set; } = new();

    /// <summary>Raised after the theme changed so UI (toggle label, etc.) can refresh.</summary>
    public static event Action<string>? ThemeChanged;

    /// <summary>File passed on the command line, opened once the main window loads.</summary>
    public static string? PendingFile { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CurrentSettings = Settings.Load();
        ApplyTheme(CurrentSettings.Theme);
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            PendingFile = Path.GetFullPath(e.Args[0]);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Final settings save happens in MainWindow.Closing (it has the real window geometry).
        Settings.Save(CurrentSettings);
        base.OnExit(e);
    }

    /// <summary>Swaps the merged theme dictionary. Unknown names fall back to Dark.</summary>
    public static void ApplyTheme(string theme)
    {
        var normalized = ThemeNames.Normalize(theme);
        CurrentSettings.Theme = normalized;

        var merge = Application.Current.Resources.MergedDictionaries;
        merge.Clear();
        var uri = new Uri($"Themes/{normalized}.xaml", UriKind.Relative);
        merge.Add(new ResourceDictionary { Source = uri });

        ThemeChanged?.Invoke(normalized);
    }
}