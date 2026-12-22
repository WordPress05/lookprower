using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;
using lookprower.Services;

namespace lookprower;

/// <summary>
/// Desktop floating window: polls the hardware snapshot once per second
/// and rebuilds the rows. Drag anywhere to move, ✕ to exit.
/// Power sensors are shown for every device that exposes them
/// (CPU package, GPU board, battery, PSU, ...); one representative
/// temperature and load sensor per device are shown alongside.
/// </summary>
public partial class MainWindow : Window
{
    private readonly HardwareMonitorService _monitor = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        InitializeComponent();

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        CloseButton.Click += (_, _) => Close();
        Closed += (_, _) => _monitor.Dispose();

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            var snapshot = _monitor.Snapshot();
            Render(snapshot);
            HintText.Text = snapshot.HasAnyPower
                ? "拖动移动 · 右上角 ✕ 退出"
                : "未读到功率传感器：请以管理员身份运行（CPU 功率通常需要管理员权限）";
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

    private static List<(string Label, string Value)> BuildRows(HardwareReading hw)
    {
        var rows = new List<(string, string)>();

        // All available power sensors, e.g. "CPU Package", GPU board power, battery discharge.
        foreach (var s in hw.Sensors.Where(s => s.Type == SensorType.Power && s.Value.HasValue))
            rows.Add((s.Name, $"{s.Value.GetValueOrDefault():F1} W"));

        var temp = Pick(hw, SensorType.Temperature, "Package", "Core");
        if (temp is not null)
            rows.Add((temp.Name, $"{temp.Value.GetValueOrDefault():F0} °C"));

        var load = Pick(hw, SensorType.Load, "Total", "Core", "GPU");
        if (load is not null)
            rows.Add((load.Name, $"{load.Value.GetValueOrDefault():F0} %"));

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
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
