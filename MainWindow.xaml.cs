using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;
using lookprower.Services;

namespace lookprower;

/// <summary>
/// Desktop floating window: polls the hardware snapshot at the configured
/// interval and rebuilds the rows. Drag anywhere (except buttons) to move,
/// ⚙ opens settings, ✕ exits. Sensors that exist but have no reading
/// (commonly CPU temperature/power without elevation) are shown as
/// "未读到" instead of being silently hidden.
/// </summary>
public partial class MainWindow : Window
{
    private readonly HardwareMonitorService _monitor = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly AppSettings _settings;

    private static readonly bool IsAdministrator =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public MainWindow()
    {
        _settings = SettingsStore.Load();
        InitializeComponent();

        if (_settings.WindowLeft.HasValue) Left = _settings.WindowLeft.Value;
        if (_settings.WindowTop.HasValue) Top = _settings.WindowTop.Value;
        Opacity = Math.Clamp(_settings.Opacity, 0.4, 1.0);
        Topmost = _settings.Topmost;
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, _settings.RefreshSeconds));

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
                return;
            // Let button clicks work: only start a drag when the press is not over a button.
            if (SettingsButton.IsMouseOver || CloseButton.IsMouseOver)
                return;
            DragMove();
        };
        CloseButton.Click += (_, _) => Close();
        SettingsButton.Click += (_, _) => OpenSettings();
        Closed += (_, _) =>
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            SettingsStore.Save(_settings);
            _monitor.Dispose();
        };

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void OpenSettings()
    {
        try
        {
            // Modal + owned + centered on this window: always appears next to the
            // floating window (on the same monitor) and takes focus, instead of
            // opening modeless at screen center where it is easy to miss.
            var groups = SensorSelection.BuildChoices(_monitor.Snapshot(), _settings);
            var win = new SettingsWindow(_settings, ApplySettings, IsAdministrator, IsPawnIoRunning(), groups) { Owner = this };
            win.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开设置失败：{ex.Message}", "lookprower", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>True when the PawnIO kernel driver service exists and is running.</summary>
    private static bool IsPawnIoRunning()
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", "query PawnIO")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(3000)) return false;
            return p.ExitCode == 0 && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        Opacity = Math.Clamp(settings.Opacity, 0.4, 1.0);
        Topmost = settings.Topmost;
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, settings.RefreshSeconds));
        SettingsStore.Save(settings);
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            var snapshot = _monitor.Snapshot();
            Render(snapshot);
            HintText.Text =
                !IsAdministrator
                    ? "未以管理员运行：CPU 温度/功率可能读不到，⚙ 设置里可重启为管理员 · 拖动移动"
                    : snapshot.HasAnyPower
                        ? "拖动移动 · ⚙ 设置 · ✕ 退出"
                        : "未读到功率数据 · ⚙ 设置";
        }
        catch (Exception ex)
        {
            HintText.Text = $"读取传感器失败：{ex.Message}";
        }
    }

    private void Render(PowerSnapshot snapshot)
    {
        ContentPanel.Children.Clear();

        foreach (var hw in snapshot.Hardware)
        {
            var rows = BuildRows(hw);
            if (rows.Count == 0)
                continue;

            var title = new TextBlock
            {
                Text = Truncate(hw.Name, 34),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xC8, 0xFF)),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 2),
            };
            ContentPanel.Children.Add(title);

            foreach (var (label, value) in rows)
                ContentPanel.Children.Add(MakeRow(label, value));
        }

        if (ContentPanel.Children.Count == 0)
        {
            ContentPanel.Children.Add(new TextBlock
            {
                Text = "暂无传感器数据…",
                Foreground = Brushes.Gray,
                FontSize = 12,
            });
        }
    }

    private List<(string Label, string Value)> BuildRows(HardwareReading hw)
    {
        // Per-sensor selection mode: show exactly the sensors the user picked.
        if (_settings.VisibleSensors is not null)
        {
            var selected = new HashSet<string>(_settings.VisibleSensors);
            return hw.Sensors
                .Where(s => selected.Contains(s.Key))
                .OrderBy(s => SensorSelection.TypePriority(s.Type))
                .Select(s => (s.Name, SensorSelection.FormatValue(s)))
                .ToList();
        }

        var rows = new List<(string, string)>();

        if (_settings.ShowPower)
        {
            // Real readings only: without elevation LHM returns dummy 0 W values.
            var powers = hw.Sensors
                .Where(s => s.Type == SensorType.Power && s.Value.HasValue && Math.Abs(s.Value.Value) > 0.01f)
                .ToList();
            foreach (var s in powers)
                rows.Add((s.Name, $"{s.Value.GetValueOrDefault():F1} W"));

            var hasPowerSensor = hw.Sensors.Any(s => s.Type == SensorType.Power);
            var isGpu = hw.Type.ToString().StartsWith("Gpu", StringComparison.Ordinal);
            if (powers.Count == 0 && (hasPowerSensor || isGpu))
                rows.Add(("功率", "未读到"));
        }

        if (_settings.ShowTemperature)
        {
            var temp = Pick(hw, SensorType.Temperature, "Package", "Core");
            if (temp is not null)
                rows.Add((temp.Name, $"{temp.Value.GetValueOrDefault():F0} °C"));
            else if (hw.Sensors.Any(s => s.Type == SensorType.Temperature))
                rows.Add(("温度", "未读到"));
        }

        if (_settings.ShowLoad)
        {
            var load = Pick(hw, SensorType.Load, "Total", "Core", "GPU");
            if (load is not null)
                rows.Add((load.Name, $"{load.Value.GetValueOrDefault():F0} %"));
        }

        // Battery percentage is useful next to the discharge wattage.
        if (hw.Type == HardwareType.Battery)
        {
            var level = hw.Sensors.FirstOrDefault(s => s.Type == SensorType.Level && s.Value.HasValue);
            if (level is not null)
                rows.Add((level.Name, $"{level.Value!.Value:F0} %"));
        }

        return rows;
    }

    private static SensorReading? Pick(HardwareReading hw, SensorType type, params string[] preferred)
    {
        var candidates = hw.Sensors.Where(s => s.Type == type && s.Value.HasValue).ToList();
        foreach (var key in preferred)
        {
            var hit = candidates.FirstOrDefault(s => s.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }
        return candidates.FirstOrDefault();
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";

    private static Grid MakeRow(string label, string value)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });

        var left = new TextBlock { Text = label, Foreground = Brushes.LightGray, FontSize = 12 };
        var right = new TextBlock
        {
            Text = value,
            Foreground = Brushes.White,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }
}
