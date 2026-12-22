using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace lookprower.Services;

/// <summary>One selectable sensor row in the settings checklist.</summary>
public sealed record SensorChoice(string Key, string Label, bool IsChecked);

/// <summary>Selectable sensors grouped by device, for the settings checklist.</summary>
public sealed record SensorChoiceGroup(string HardwareName, IReadOnlyList<SensorChoice> Choices);

/// <summary>
/// Rules for the per-sensor display selection: which sensors are offered
/// in settings, which of them the default (category-based) display shows,
/// and how a selected reading is formatted.
/// </summary>
public static class SensorSelection
{
    private static readonly Regex PerCoreLoad = new(@"#\d+\s*$", RegexOptions.Compiled);

    /// <summary>
    /// Sensors offered for individual selection: all power sensors, all
    /// temperatures except TjMax-distance derivatives, battery level, and
    /// aggregate loads (per-thread/per-core/D3D loads are excluded to keep
    /// the list usable).
    /// </summary>
    public static bool IsCandidate(SensorReading s) => s.Type switch
    {
        SensorType.Power => true,
        SensorType.Level => true,
        SensorType.Temperature => !s.Name.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase),
        SensorType.Load => !s.Name.Contains("Thread", StringComparison.OrdinalIgnoreCase)
                           && !s.Name.StartsWith("D3D", StringComparison.OrdinalIgnoreCase)
                           && !PerCoreLoad.IsMatch(s.Name),
        _ => false,
    };

    /// <summary>Display order: power first, then temperature, load, level, others.</summary>
    public static int TypePriority(SensorType type) => type switch
    {
        SensorType.Power => 0,
        SensorType.Temperature => 1,
        SensorType.Load => 2,
        SensorType.Level => 3,
        _ => 4,
    };

    /// <summary>Formats a selected reading; unreadable readings show as 未读到.</summary>
    public static string FormatValue(SensorReading s)
    {
        // Without elevation/driver LHM reports dummy 0 W power values.
        if (!s.Value.HasValue || (s.Type == SensorType.Power && Math.Abs(s.Value.Value) <= 0.01f))
            return "未读到";

        var v = s.Value.Value;
        return s.Type switch
        {
            SensorType.Power => $"{v:F1} W",
            SensorType.Temperature => $"{v:F0} °C",
            SensorType.Load => $"{v:F0} %",
            SensorType.Level => $"{v:F0} %",
            _ => $"{v:F1}",
        };
    }

    /// <summary>Keys the default category-based display would show for this device.</summary>
    public static HashSet<string> DefaultVisibleKeys(HardwareReading hw, AppSettings settings)
    {
        var keys = new HashSet<string>();

        if (settings.ShowPower)
        {
            var powers = hw.Sensors
                .Where(s => s.Type == SensorType.Power && s.Value.HasValue && Math.Abs(s.Value.Value) > 0.01f)
                .ToList();
            foreach (var s in powers)
                keys.Add(s.Key);
            if (powers.Count == 0)
            {
                // Placeholder row: mark the first power sensor if one exists.
                var first = hw.Sensors.FirstOrDefault(s => s.Type == SensorType.Power);
                if (first is not null)
                    keys.Add(first.Key);
            }
        }

        if (settings.ShowTemperature)
        {
            var temp = PickRepresentative(hw, SensorType.Temperature, "Package", "Core");
            if (temp is not null)
                keys.Add(temp.Key);
        }

        if (settings.ShowLoad)
        {
            var load = PickRepresentative(hw, SensorType.Load, "Total", "Core", "GPU");
            if (load is not null)
                keys.Add(load.Key);
        }

        if (hw.Type == HardwareType.Battery)
        {
            var level = hw.Sensors.FirstOrDefault(s => s.Type == SensorType.Level && s.Value.HasValue);
            if (level is not null)
                keys.Add(level.Key);
        }

        return keys;
    }

    /// <summary>Effective visible keys: explicit per-sensor selection, else defaults.</summary>
    public static HashSet<string> EffectiveVisibleKeys(HardwareReading hw, AppSettings settings) =>
        settings.VisibleSensors is null
            ? DefaultVisibleKeys(hw, settings)
            : new HashSet<string>(settings.VisibleSensors);

    /// <summary>Builds the settings checklist groups from a snapshot.</summary>
    public static IReadOnlyList<SensorChoiceGroup> BuildChoices(PowerSnapshot snapshot, AppSettings settings)
    {
        var groups = new List<SensorChoiceGroup>();
        HashSet<string>? explicitSelection = settings.VisibleSensors is null
            ? null
            : new HashSet<string>(settings.VisibleSensors);

        foreach (var hw in snapshot.Hardware)
        {
            var defaultKeys = DefaultVisibleKeys(hw, settings);
            var choices = hw.Sensors
                .Where(IsCandidate)
                .Select(s => new SensorChoice(
                    s.Key,
                    $"{s.Name}（{TypeLabel(s.Type)}）",
                    explicitSelection is not null ? explicitSelection.Contains(s.Key) : defaultKeys.Contains(s.Key)))
                .ToList();

            if (choices.Count > 0)
                groups.Add(new SensorChoiceGroup(hw.Name, choices));
        }

        return groups;
    }

    private static string TypeLabel(SensorType type) => type switch
    {
        SensorType.Power => "功率",
        SensorType.Temperature => "温度",
        SensorType.Load => "占用率",
        SensorType.Level => "电量",
        _ => type.ToString(),
    };

    private static SensorReading? PickRepresentative(HardwareReading hw, SensorType type, params string[] preferred)
    {
        var candidates = hw.Sensors.Where(s => s.Type == type).ToList();
        foreach (var key in preferred)
        {
            var hit = candidates.FirstOrDefault(s => s.Value.HasValue
                && s.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }

        var withValue = candidates.FirstOrDefault(s => s.Value.HasValue);
        if (withValue is not null)
            return withValue;

        // No reading anywhere: fall back to the preferred/first sensor so the
        // settings checklist can represent the "未读到" placeholder row.
        foreach (var key in preferred)
        {
            var hit = candidates.FirstOrDefault(s => s.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }
        return candidates.FirstOrDefault();
    }
}
