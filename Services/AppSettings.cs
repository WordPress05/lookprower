namespace lookprower.Services;

/// <summary>User preferences, persisted as JSON by <see cref="SettingsStore"/>.</summary>
public sealed class AppSettings
{
    public bool ShowPower { get; set; } = true;
    public bool ShowTemperature { get; set; } = true;
    public bool ShowLoad { get; set; } = true;

    /// <summary>
    /// Per-sensor selection (keys built by <see cref="HardwareMonitorService"/>).
    /// Null means "use the default category-based display"; a non-null list
    /// (possibly empty) means show exactly these sensors.
    /// </summary>
    public List<string>? VisibleSensors { get; set; }

    /// <summary>"list" = numeric rows, "trend" = history chart of the selected sensors.</summary>
    public string DisplayMode { get; set; } = "list";

    /// <summary>Electricity price in yuan per kWh, for energy cost estimates.</summary>
    public double ElectricityPricePerKwh { get; set; } = 0.6;
    public bool Topmost { get; set; } = true;
    public double Opacity { get; set; } = 1.0;
    public int RefreshSeconds { get; set; } = 1;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
}
