namespace lookprower.Services;

/// <summary>User preferences, persisted as JSON by <see cref="SettingsStore"/>.</summary>
public sealed class AppSettings
{
    public bool ShowPower { get; set; } = true;
    public bool ShowTemperature { get; set; } = true;
    public bool ShowLoad { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public double Opacity { get; set; } = 1.0;
    public int RefreshSeconds { get; set; } = 1;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
}
