using System.Windows;
using System.Windows.Controls;
using JsonEditor.Core;

namespace JsonEditor;

/// <summary>Settings dialog: font size selector (applied live and persisted).</summary>
public partial class SettingsWindow : Window
{
    private static readonly int[] FontSizeChoices = [10, 11, 12, 13, 14, 16, 18, 20, 22, 24];

    private readonly Action<double> _applyFontSize;
    private bool _suppress;

    public SettingsWindow(Action<double> applyFontSize)
    {
        InitializeComponent();
        _applyFontSize = applyFontSize;

        foreach (var size in FontSizeChoices)
            FontSizeBox.Items.Add(size.ToString());

        var current = App.CurrentSettings.FontSize;
        var index = Array.IndexOf(FontSizeChoices, (int)current);
        _suppress = true;
        FontSizeBox.SelectedIndex = index >= 0 ? index : FontSizeChoices.ToList().IndexOf(13);
        _suppress = false;
    }

    private void OnFontSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || FontSizeBox.SelectedIndex < 0) return;
        var size = double.Parse((string)FontSizeBox.SelectedItem);

        _applyFontSize(size);                       // live preview
        App.CurrentSettings.FontSize = size;         // persist for next launch
        App.Settings.Save(App.CurrentSettings);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}