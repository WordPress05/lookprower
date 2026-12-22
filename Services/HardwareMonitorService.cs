using LibreHardwareMonitor.Hardware;

namespace lookprower.Services;

public sealed record SensorReading(string Name, SensorType Type, float? Value, string Key);

public sealed record HardwareReading(
    string Name,
    HardwareType Type,
    IReadOnlyList<SensorReading> Sensors);

public sealed record PowerSnapshot(IReadOnlyList<HardwareReading> Hardware, bool HasAnyPower);

/// <summary>
/// Thin wrapper around LibreHardwareMonitorLib (MPL-2.0,
/// https://github.com/LibreHardwareMonitor/LibreHardwareMonitor).
/// Enables CPU/GPU/battery/PSU/power-monitor groups and returns a
/// plain snapshot so the UI never touches LHM types directly.
/// CPU package power usually needs an elevated (administrator) process.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsBatteryEnabled = true,
        IsPsuEnabled = true,
        IsPowerMonitorEnabled = true,
    };

    private bool _opened;

    public PowerSnapshot Snapshot()
    {
        if (!_opened)
        {
            _computer.Open();
            _opened = true;
        }

        var result = new List<HardwareReading>();
        var hasPower = false;

        foreach (var hardware in _computer.Hardware)
        {
            hardware.Update();

            var sensors = hardware.Sensors
                .Select(s => new SensorReading(
                    s.Name,
                    s.SensorType,
                    s.Value,
                    $"{hardware.HardwareType}|{hardware.Name}|{s.SensorType}|{s.Name}"))
                .ToList();

            // Without elevation LHM reports dummy 0 W power values; only count real readings.
            if (sensors.Any(s => s.Type == SensorType.Power && s.Value.HasValue && Math.Abs(s.Value.Value) > 0.01f))
                hasPower = true;

            result.Add(new HardwareReading(hardware.Name, hardware.HardwareType, sensors));
        }

        return new PowerSnapshot(result, hasPower);
    }

    public void Dispose()
    {
        if (_opened)
            _computer.Close();
    }
}
