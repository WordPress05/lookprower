using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using lookprower.Services;

namespace lookprower;

/// <summary>
/// Preferences window. Every change mutates the shared settings object and
/// invokes the callback immediately, so the main window updates live.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _onChanged;
    private bool _loading = true;

    public SettingsWindow(AppSettings settings, Action<AppSettings> onChanged, bool isAdministrator)
    {
        InitializeComponent();
        _settings = settings;
        _onChanged = onChanged;

        ShowPowerCheck.IsChecked = settings.ShowPower;
        ShowTemperatureCheck.IsChecked = settings.ShowTemperature;
        ShowLoadCheck.IsChecked = settings.ShowLoad;
        TopmostCheck.IsChecked = settings.Topmost;
        OpacitySlider.Value = settings.Opacity * 100;
        OpacityValue.Text = $"{settings.Opacity * 100:F0}%";
        RefreshCombo.SelectedItem = settings.RefreshSeconds switch
        {
            2 => RefreshCombo.Items[1],
            5 => RefreshCombo.Items[2],
            _ => RefreshCombo.Items[0],
        };

        RestartAdminButton.Visibility = isAdministrator ? Visibility.Collapsed : Visibility.Visible;
        RestartAdminButton.Click += (_, _) => RestartElevated();
        CloseButton.Click += (_, _) => Close();

        ShowPowerCheck.Click += (_, _) => { _settings.ShowPower = ShowPowerCheck.IsChecked == true; Changed(); };
        ShowTemperatureCheck.Click += (_, _) => { _settings.ShowTemperature = ShowTemperatureCheck.IsChecked == true; Changed(); };
        ShowLoadCheck.Click += (_, _) => { _settings.ShowLoad = ShowLoadCheck.IsChecked == true; Changed(); };
        TopmostCheck.Click += (_, _) => { _settings.Topmost = TopmostCheck.IsChecked == true; Changed(); };
        OpacitySlider.ValueChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.Opacity = OpacitySlider.Value / 100.0;
            OpacityValue.Text = $"{OpacitySlider.Value:F0}%";
            Changed();
        };
        RefreshCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || RefreshCombo.SelectedItem is not ComboBoxItem item) return;
            if (int.TryParse(item.Tag?.ToString(), out var seconds))
            {
                _settings.RefreshSeconds = seconds;
                Changed();
            }
        };

        _loading = false;
    }

    private void Changed() => _onChanged(_settings);

    private void RestartElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            Process.Start(new ProcessStartInfo(exe) { Verb = "runas", UseShellExecute = true });
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // User cancelled the UAC prompt; stay in the current (non-elevated) instance.
            MessageBox.Show(this, "已取消管理员重启，仍以普通权限运行（CPU 温度/功率可能读不到）。",
                "lookprower", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"管理员重启失败：{ex.Message}", "lookprower", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
