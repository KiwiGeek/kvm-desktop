using System.Windows;
using JetKVM.Desktop.Core;
using Wpf.Ui.Controls;

namespace JetKVM.Desktop.Views;

public partial class SettingsDialog : FluentWindow
{
    private bool _loading = true;

    public SettingsDialog()
    {
        InitializeComponent();
        var s = AppSettings.Current;
        BackgroundToggle.IsChecked = s.BackgroundArt;
        StrengthSlider.Value = s.ClampedStrength;
        StrengthRow.IsEnabled = s.BackgroundArt;
        _loading = false;
    }

    private void OnBackgroundToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = BackgroundToggle.IsChecked == true;
        StrengthRow.IsEnabled = on;
        AppSettings.Update(s => s.BackgroundArt = on);
    }

    private void OnStrengthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        AppSettings.Update(s => s.BackgroundArtStrength = Math.Round(e.NewValue, 2));
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
