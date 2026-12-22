using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;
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
    private readonly List<CheckBox> _sensorChecks = new();
    private readonly HashSet<string> _defaultKeys = new();
    private readonly Func<IReadOnlyList<SensorStatRow>> _statsProvider;
    private readonly Action _resetStats;
    private bool _loading = true;
    private bool _bulkUpdating;

    public SettingsWindow(AppSettings settings, Action<AppSettings> onChanged, bool isAdministrator, bool pawnioInstalled, IReadOnlyList<SensorChoiceGroup> sensorGroups, Func<IReadOnlyList<SensorStatRow>> statsProvider, Action resetStats)
    {
        InitializeComponent();
        _settings = settings;
        _onChanged = onChanged;
        _statsProvider = statsProvider;
        _resetStats = resetStats;

        PriceTextBox.Text = settings.ElectricityPricePerKwh.ToString("0.00", CultureInfo.InvariantCulture);
        BuildStatsPanel();

        DisplayModeCombo.SelectedItem = string.Equals(settings.DisplayMode, "trend", StringComparison.OrdinalIgnoreCase)
            ? DisplayModeCombo.Items[1]
            : DisplayModeCombo.Items[0];
        foreach (var key in sensorGroups.SelectMany(g => g.Choices).Where(c => c.IsChecked).Select(c => c.Key))
            _defaultKeys.Add(key);
        BuildSensorList(sensorGroups);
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
        InstallPawnioButton.Visibility = pawnioInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallPawnioButton.Click += (_, _) => InstallPawnioDriver();
        CloseButton.Click += (_, _) => Close();

        SelectAllButton.Click += (_, _) =>
        {
            _bulkUpdating = true;
            foreach (var check in _sensorChecks)
                check.IsChecked = true;
            _bulkUpdating = false;
            SaveSensorSelection();
        };
        RestoreDefaultButton.Click += (_, _) =>
        {
            _settings.VisibleSensors = null;
            _settings.ShowPower = _settings.ShowTemperature = _settings.ShowLoad = true;
            _bulkUpdating = true;
            foreach (var check in _sensorChecks)
                check.IsChecked = check.Tag is string key && _defaultKeys.Contains(key);
            _bulkUpdating = false;
            Changed();
        };
        DisplayModeCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || DisplayModeCombo.SelectedItem is not ComboBoxItem item) return;
            _settings.DisplayMode = item.Tag?.ToString() ?? "list";
            Changed();
        };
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
        PriceTextBox.TextChanged += (_, _) =>
        {
            if (_loading)
                return;
            if (TryParsePrice(PriceTextBox.Text, out var price))
            {
                _settings.ElectricityPricePerKwh = price;
                Changed();
                BuildStatsPanel();
            }
        };
        RefreshStatsButton.Click += (_, _) => BuildStatsPanel();
        ResetStatsButton.Click += (_, _) =>
        {
            var answer = MessageBox.Show(this, "确定清零本次统计和累计用电量吗？",
                "lookprower", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                _resetStats();
                BuildStatsPanel();
            }
        };

        _loading = false;
    }

    private void Changed() => _onChanged(_settings);

    private void BuildSensorList(IReadOnlyList<SensorChoiceGroup> groups)
    {
        SensorListPanel.Children.Clear();
        _sensorChecks.Clear();

        if (groups.Count == 0)
        {
            SensorListPanel.Children.Add(new TextBlock
            {
                Text = "暂无传感器数据…",
                Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(0, 2, 0, 2),
            });
            return;
        }

        foreach (var group in groups)
        {
            SensorListPanel.Children.Add(new TextBlock
            {
                Text = group.HardwareName,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 8, 0, 2),
            });

            foreach (var choice in group.Choices)
            {
                var check = new CheckBox
                {
                    Content = choice.Label,
                    IsChecked = choice.IsChecked,
                    Tag = choice.Key,
                    Margin = new Thickness(14, 2, 0, 2),
                };
                // Checked/Unchecked (not Click): also fires for automation toggles.
                check.Checked += (_, _) => SaveSensorSelection();
                check.Unchecked += (_, _) => SaveSensorSelection();
                _sensorChecks.Add(check);
                SensorListPanel.Children.Add(check);
            }
        }
    }

    private void SaveSensorSelection()
    {
        if (_loading || _bulkUpdating)
            return;
        _settings.VisibleSensors = _sensorChecks
            .Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag)
            .ToList();
        // An explicit per-sensor selection replaces the category toggles.
        _settings.ShowPower = _settings.ShowTemperature = _settings.ShowLoad = true;
        Changed();
    }

    private static bool TryParsePrice(string text, out double price)
    {
        price = 0;
        return (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out price)
                || double.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out price))
               && price >= 0;
    }

    private void BuildStatsPanel()
    {
        var price = _settings.ElectricityPricePerKwh;
        var rows = _statsProvider();
        var powerRows = rows.Where(r => r.Type == SensorType.Power).ToList();
        var sessionKwh = powerRows.Sum(r => r.SessionEnergyKwh);
        var totalKwh = powerRows.Sum(r => r.TotalEnergyKwh);
        TotalSummaryText.Text =
            $"本次运行用电：{sessionKwh:F3} kWh（约 {sessionKwh * price:F2} 元）    " +
            $"累计用电：{totalKwh:F3} kWh（约 {totalKwh * price:F2} 元）";

        StatsPanel.Children.Clear();

        if (rows.Count == 0)
        {
            StatsPanel.Children.Add(new TextBlock
            {
                Text = "暂无统计数据…（运行几秒后刷新）",
                Foreground = System.Windows.Media.Brushes.Gray,
                FontSize = 12,
            });
            return;
        }

        StatsPanel.Children.Add(MakeStatGrid(new[] { "名称", "当前", "最小", "最大", "平均", "用电量(kWh)", "费用(元)" }, header: true));

        foreach (var group in rows.GroupBy(r => r.HardwareName))
        {
            StatsPanel.Children.Add(new TextBlock
            {
                Text = group.Key,
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 2),
            });

            foreach (var row in group)
            {
                var isPower = row.Type == SensorType.Power;
                StatsPanel.Children.Add(MakeStatGrid(new[]
                {
                    row.SensorName,
                    FormatStatValue(row.Type, row.Current),
                    FormatStatValue(row.Type, row.Min),
                    FormatStatValue(row.Type, row.Max),
                    FormatStatValue(row.Type, row.Average),
                    isPower ? $"{row.TotalEnergyKwh:F3}" : "—",
                    isPower ? $"{row.TotalEnergyKwh * price:F2}" : "—",
                }, header: false));
            }
        }
    }

    private static Grid MakeStatGrid(string[] cells, bool header)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        var widths = new[] { 1.7, 0.85, 0.7, 0.7, 0.7, 1.0, 0.8 };
        for (var col = 0; col < cells.Length; col++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[col], GridUnitType.Star) });
            var text = new TextBlock
            {
                Text = cells[col],
                FontSize = header ? 10 : 11,
                FontWeight = header ? FontWeights.Bold : FontWeights.Normal,
                Foreground = header ? System.Windows.Media.Brushes.Gray : System.Windows.Media.Brushes.Black,
                Margin = new Thickness(0, 0, 4, 0),
            };
            if (col > 0)
                text.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(text, col);
            grid.Children.Add(text);
        }
        return grid;
    }

    private static string FormatStatValue(SensorType type, double? value)
    {
        if (!value.HasValue)
            return "未读到";
        var v = value.Value;
        return type switch
        {
            SensorType.Power => $"{v:F1} W",
            SensorType.Temperature => $"{v:F0} °C",
            SensorType.Load => $"{v:F0} %",
            SensorType.Level => $"{v:F0} %",
            _ => $"{v:F1}",
        };
    }

    /// <summary>
    /// Launches the bundled, unmodified official PawnIO setup
    /// (drivers/PawnIO_setup.exe, signed by namazso.eu). The user still
    /// confirms inside the installer wizard; nothing is installed silently.
    /// </summary>
    private void InstallPawnioDriver()
    {
        var installer = Path.Combine(AppContext.BaseDirectory, "drivers", "PawnIO_setup.exe");
        if (!File.Exists(installer))
        {
            MessageBox.Show(this,
                "未找到随附的 PawnIO_setup.exe。请从 https://pawnio.eu 下载官方安装程序后手动安装。",
                "lookprower", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(installer) { Verb = "runas", UseShellExecute = true });
            MessageBox.Show(this,
                "PawnIO 安装向导已启动，请按向导完成安装。安装完成后请关闭并重新以管理员身份运行 lookprower。",
                "lookprower", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "已取消 PawnIO 安装。",
                "lookprower", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"启动 PawnIO 安装程序失败：{ex.Message}",
                "lookprower", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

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
