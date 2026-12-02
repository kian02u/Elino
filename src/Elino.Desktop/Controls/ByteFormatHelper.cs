using Elino.Application.Services;

namespace Elino.Desktop.Controls;

public static class ByteFormatHelper
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return idx == 0 ? $"{value:0} {units[idx]}" : $"{value:0.00} {units[idx]}";
    }

    public static string FormatSpeed(long bytesPerSec)
        => $"{FormatBytes(bytesPerSec)}/s";

    public static string FormatDuration(TimeSpan elapsed)
        => $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    public static string GetLatencyColor(int? latencyMs)
        => SmartServerSelector.GetLatencyColorHex(latencyMs);
}
