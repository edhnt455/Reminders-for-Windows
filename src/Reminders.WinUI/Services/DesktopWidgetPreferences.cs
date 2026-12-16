namespace Reminders.Windows.Services;

internal sealed record DesktopWidgetPreferences
{
    public bool Visible { get; set; }
    public bool AlwaysOnTop { get; set; }
    public string LockMode { get; set; } = "none";
    public string Style { get; set; } = "apple";
    public string Theme { get; set; } = "system";
    public int Opacity { get; set; } = 80;
    public int FontSize { get; set; } = 14;
    public bool Border { get; set; } = true;
    public bool Shadow { get; set; } = true;
    public string Selection { get; set; } = "today";
    public int? X { get; set; }
    public int? Y { get; set; }
    public int Width { get; set; } = 320;
    public int Height { get; set; } = 480;
}
