using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;

namespace ScenarioConverter.Models;

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;

    public string Level { get; init; } = "INFO";

    public string Message { get; init; } = "";

    public MediaBrush Color => Level switch
    {
        "ERROR" => MediaBrushes.IndianRed,
        "WARN" => MediaBrushes.Gold,
        "SUCCESS" => MediaBrushes.LightGreen,
        "DEBUG" => MediaBrushes.LightSlateGray,
        _ => MediaBrushes.LightSkyBlue
    };
}