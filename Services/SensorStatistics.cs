using System.IO;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace lookprower.Services;

/// <summary>Statistics for one sensor, shown in the settings statistics tab.</summary>
public sealed record SensorStatRow(
    string Key,
    string HardwareName,
    string SensorName,
    SensorType Type,
    float? Current,
    float? Min,
    float? Max,
    double? Average,
    double SessionEnergyKwh,
    double TotalEnergyKwh,
    TimeSpan Duration);

/// <summary>
/// Accumulates per-sensor statistics from snapshots: count/min/max/average
/// for every candidate sensor, and energy (kWh) for power sensors by
/// trapezoidal integration over the sampling interval. Session energy is
/// kept in memory; cumulative energy per sensor is persisted to
/// %LOCALAPPDATA%\lookprower\stats.json and survives restarts.
/// </summary>
public sealed class SensorStatistics
{
    private sealed class MutableStat
    {
        public required string HardwareName { get; init; }
        public required string SensorName { get; init; }
        public required SensorType Type { get; init; }
        public int Count { get; set; }
        public float Min { get; set; } = float.MaxValue;
        public float Max { get; set; } = float.MinValue;
        public double Sum { get; set; }
        public float? Current { get; set; }
        public float? Previous { get; set; }
        public double SessionKwh { get; set; }
        public DateTime FirstSeenUtc { get; set; }
    }

    private static readonly string TotalsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "lookprower", "stats.json");

    private readonly Dictionary<string, MutableStat> _stats = new();
    private readonly List<string> _order = new();
    private readonly Dictionary<string, double> _totals = new();
    private DateTime? _lastSampleUtc;

    public void LoadTotals()
    {
        try
        {
            if (File.Exists(TotalsPath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(TotalsPath));
                if (loaded is not null)
                {
                    _totals.Clear();
                    foreach (var (key, value) in loaded)
                        _totals[key] = value;
                }
            }
        }
        catch
        {
            // Corrupt totals file: start from zero rather than crash.
        }
    }

    public void SaveTotals()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TotalsPath)!);
            File.WriteAllText(TotalsPath, JsonSerializer.Serialize(_totals));
        }
        catch
        {
            // Best effort: failing to persist statistics must not crash the app.
        }
    }

    public void Observe(PowerSnapshot snapshot, DateTime nowUtc)
    {
        var interval = _lastSampleUtc is null ? TimeSpan.Zero : nowUtc - _lastSampleUtc.Value;
        if (interval < TimeSpan.Zero)
            interval = TimeSpan.Zero;
        if (interval > TimeSpan.FromMinutes(1))
            interval = TimeSpan.Zero;

        foreach (var hw in snapshot.Hardware)
        {
            foreach (var s in hw.Sensors.Where(SensorSelection.IsCandidate))
            {
                if (!_stats.TryGetValue(s.Key, out var stat))
                {
                    stat = new MutableStat
                    {
                        HardwareName = hw.Name,
                        SensorName = s.Name,
                        Type = s.Type,
                        FirstSeenUtc = nowUtc,
                    };
                    _stats[s.Key] = stat;
                    _order.Add(s.Key);
                }

                var value = s.Value.HasValue
                            && !(s.Type == SensorType.Power && Math.Abs(s.Value.Value) <= 0.01f)
                    ? s.Value
                    : null;

                if (value.HasValue)
                {
                    var v = value.Value;
                    stat.Count++;
                    stat.Sum += v;
                    if (v < stat.Min) stat.Min = v;
                    if (v > stat.Max) stat.Max = v;
                    stat.Current = v;

                    if (s.Type == SensorType.Power && stat.Previous.HasValue && interval > TimeSpan.Zero)
                    {
                        var wattHours = (stat.Previous.Value + v) / 2.0 * interval.TotalHours;
                        var kwh = wattHours / 1000.0;
                        stat.SessionKwh += kwh;
                        _totals[s.Key] = (_totals.TryGetValue(s.Key, out var total) ? total : 0) + kwh;
                    }

                    stat.Previous = v;
                }
                else
                {
                    stat.Current = null;
                    stat.Previous = null;
                }
            }
        }

        _lastSampleUtc = nowUtc;
    }

    public IReadOnlyList<SensorStatRow> GetRows()
    {
        var now = _lastSampleUtc ?? DateTime.UtcNow;
        return _order
            .Select(key =>
            {
                var stat = _stats[key];
                return new SensorStatRow(
                    key,
                    stat.HardwareName,
                    stat.SensorName,
                    stat.Type,
                    stat.Current,
                    stat.Count > 0 ? stat.Min : null,
                    stat.Count > 0 ? stat.Max : null,
                    stat.Count > 0 ? stat.Sum / stat.Count : null,
                    stat.SessionKwh,
                    _totals.TryGetValue(key, out var total) ? total : 0,
                    now - stat.FirstSeenUtc);
            })
            .ToList();
    }

    public void Reset()
    {
        _stats.Clear();
        _order.Clear();
        _totals.Clear();
        _lastSampleUtc = null;
        SaveTotals();
    }
}
