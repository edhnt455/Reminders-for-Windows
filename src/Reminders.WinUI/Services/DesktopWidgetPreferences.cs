namespace Reminders.Windows.Services;

internal sealed record DesktopWidgetPreferences
{
    public bool Visible { get; set; } = true;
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

    public void ResizeFromBottomLeft((int X, int Y, int Width, int Height) start, int dx, int dy, double scale)
    {
        Width = Math.Clamp((int)Math.Round((start.Width - dx) / scale), 240, 2400);
        Height = Math.Clamp((int)Math.Round((start.Height + dy) / scale), 150, 2400);
        X = start.X + start.Width - (int)Math.Round(Width * scale);
        Y = start.Y;
    }
}
