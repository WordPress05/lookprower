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
    private readonly Dictionary<string, Queue<float?>> _history = new();
    private const int HistoryCapacity = 120;
    private readonly SensorStatistics _statistics = new();
    private int _tickCount;

    private static readonly Color[] SeriesColors =
    {
        Color.FromRgb(0x4F, 0xC3, 0xF7), Color.FromRgb(0xFF, 0xB7, 0x4D),
        Color.FromRgb(0xAE, 0xD5, 0x81), Color.FromRgb(0xF4, 0x8F, 0xB1),
        Color.FromRgb(0xCE, 0x93, 0xD8), Color.FromRgb(0xFF, 0xF1, 0x76),
        Color.FromRgb(0x80, 0xDE, 0xEA), Color.FromRgb(0xFF, 0xAB, 0x91),
    };

    private static readonly bool IsAdministrator =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public MainWindow()
    {
        _settings = SettingsStore.Load();
        _statistics.LoadTotals();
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
            _statistics.SaveTotals();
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
            var win = new SettingsWindow(
                _settings, ApplySettings, IsAdministrator, IsPawnIoRunning(), groups,
                () => _statistics.GetRows(),
                () => { _statistics.Reset(); Refresh(); }) { Owner = this };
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
            SampleHistory(snapshot);
            _statistics.Observe(snapshot, DateTime.UtcNow);
            if (++_tickCount % 10 == 0)
                _statistics.SaveTotals();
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

    private void SampleHistory(PowerSnapshot snapshot)
    {
        foreach (var hw in snapshot.Hardware)
        {
            var visible = SensorSelection.EffectiveVisibleKeys(hw, _settings);
            foreach (var s in hw.Sensors.Where(s => visible.Contains(s.Key)))
            {
                if (!_history.TryGetValue(s.Key, out var queue))
                {
                    queue = new Queue<float?>();
                    _history[s.Key] = queue;
                }

                var value = s.Value.HasValue && !(s.Type == SensorType.Power && Math.Abs(s.Value.Value) <= 0.01f)
                    ? s.Value
                    : null;
                queue.Enqueue(value);
                while (queue.Count > HistoryCapacity)
                    queue.Dequeue();
            }
        }
    }

    private void Render(PowerSnapshot snapshot)
    {
        ContentPanel.Children.Clear();

        if (string.Equals(_settings.DisplayMode, "trend", StringComparison.OrdinalIgnoreCase))
        {
            RenderTrend(snapshot);
            return;
        }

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

    private void RenderTrend(PowerSnapshot snapshot)
    {
        var series = new List<(SensorReading Sensor, Queue<float?> Points)>();
        foreach (var hw in snapshot.Hardware)
        {
            var visible = SensorSelection.EffectiveVisibleKeys(hw, _settings);
            foreach (var s in hw.Sensors
                         .Where(s => visible.Contains(s.Key))
                         .OrderBy(s => SensorSelection.TypePriority(s.Type)))
            {
                if (_history.TryGetValue(s.Key, out var points) && points.Count >= 2)
                    series.Add((s, points));
            }
        }

        if (series.Count == 0)
        {
            ContentPanel.Children.Add(new TextBlock
            {
                Text = "趋势数据采集中…（勾选数据项后等待几秒）",
                Foreground = Brushes.Gray,
                FontSize = 12,
            });
            return;
        }

        // Group by unit with one shared axis per chart. Normalizing every
        // series independently made tiny wiggles (e.g. 3% CPU load) look
        // like full-range swings and tangled all the lines together.
        var groups = new (string Title, string AxisMaxLabel, Func<SensorType, bool> Match)[]
        {
            ("功率 (W)", "W", t => t == SensorType.Power),
            ("温度 (°C)", "C", t => t == SensorType.Temperature),
            ("占用率 / 电量 (%)", "%", t => t == SensorType.Load || t == SensorType.Level),
        };

        const double chartWidth = 252;
        const double chartHeight = 84;
        var gridBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255));
        var axisBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));

        foreach (var (title, axisKey, match) in groups)
        {
            var groupSeries = series.Where(s => match(s.Sensor.Type)).ToList();
            if (groupSeries.Count == 0)
                continue;

            var allValues = groupSeries
                .SelectMany(s => s.Points)
                .Where(p => p.HasValue)
                .Select(p => p.GetValueOrDefault())
                .ToList();
            if (allValues.Count == 0)
                continue;

            float min, max;
            if (axisKey == "W")
            {
                min = 0;
                max = allValues.Max() * 1.15f;
                if (max <= 0)
                    max = 1;
            }
            else if (axisKey == "C")
            {
                min = (float)Math.Floor(allValues.Min() - 2);
                max = (float)Math.Ceiling(allValues.Max() + 2);
                if (max - min < 5)
                    max = min + 5;
            }
            else
            {
                min = 0;
                max = 100;
            }
            var range = max - min;

            ContentPanel.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)),
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 2),
            });

            var canvas = new Canvas
            {
                Width = chartWidth,
                Height = chartHeight,
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x18)),
                Margin = new Thickness(0, 0, 0, 2),
            };

            for (var i = 1; i < 4; i++)
            {
                var y = chartHeight * i / 4;
                canvas.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = 0, X2 = chartWidth, Y1 = y, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 1,
                });
            }

            var maxLabel = new TextBlock { Text = axisKey == "%" ? "100%" : $"{max:F0}", Foreground = axisBrush, FontSize = 9 };
            Canvas.SetLeft(maxLabel, 4);
            Canvas.SetTop(maxLabel, 2);
            canvas.Children.Add(maxLabel);

            var minLabel = new TextBlock { Text = axisKey == "%" ? "0" : $"{min:F0}", Foreground = axisBrush, FontSize = 9 };
            Canvas.SetLeft(minLabel, 4);
            Canvas.SetTop(minLabel, chartHeight - 14);
            canvas.Children.Add(minLabel);

            for (var index = 0; index < groupSeries.Count; index++)
            {
                var (sensor, points) = groupSeries[index];
                var brush = new SolidColorBrush(SeriesColors[index % SeriesColors.Length]);

                var segment = new System.Windows.Shapes.Polyline { Stroke = brush, StrokeThickness = 1.5 };
                var count = points.Count;
                void Flush()
                {
                    if (segment.Points.Count >= 2)
                        canvas.Children.Add(segment);
                    segment = new System.Windows.Shapes.Polyline { Stroke = brush, StrokeThickness = 1.5 };
                }

                var i = 0;
                foreach (var value in points)
                {
                    if (!value.HasValue)
                    {
                        Flush();
                    }
                    else
                    {
                        var x = count > 1 ? i * (chartWidth / (count - 1)) : 0;
                        var y = chartHeight - (value.Value - min) / range * chartHeight;
                        segment.Points.Add(new Point(x, Math.Clamp(y, 0, chartHeight)));
                    }
                    i++;
                }
                Flush();
            }

            ContentPanel.Children.Add(canvas);

            for (var index = 0; index < groupSeries.Count; index++)
            {
                var sensor = groupSeries[index].Sensor;
                var brush = new SolidColorBrush(SeriesColors[index % SeriesColors.Length]);
                ContentPanel.Children.Add(MakeColoredRow(sensor.Name, SensorSelection.FormatValue(sensor), brush));
            }
        }
    }

    private static Grid MakeColoredRow(string label, string value, Brush color)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });

        var left = new TextBlock { Text = label, Foreground = color, FontSize = 11 };
        var right = new TextBlock
        {
            Text = value,
            Foreground = color,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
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
