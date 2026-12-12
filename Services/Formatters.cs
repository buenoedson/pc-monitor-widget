using System.Globalization;
using System.Windows.Media;

namespace PCMonitorWidget.Services;

/// <summary>
/// Utilitários de formatação de taxas, volumes e cores térmicas com cultura invariante.
/// </summary>
public static class Formatters
{
    public static readonly Color TempGreenColor = Color.FromRgb(0x10, 0xb9, 0x81);
    public static readonly Color TempAmberColor = Color.FromRgb(0xf5, 0x9e, 0x0b);
    public static readonly Color TempRedColor = Color.FromRgb(0xef, 0x44, 0x44);

    public static readonly SolidColorBrush TempGreenBrush = CreateFrozenBrush(TempGreenColor);
    public static readonly SolidColorBrush TempAmberBrush = CreateFrozenBrush(TempAmberColor);
    public static readonly SolidColorBrush TempRedBrush = CreateFrozenBrush(TempRedColor);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static string FormatBytesSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024.0)
        {
            return $"{(long)bytesPerSec} B/s";
        }

        if (bytesPerSec < 1024.0 * 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / 1024.0:F0} KB/s");
        }

        if (bytesPerSec < 1024.0 * 1024.0 * 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / (1024.0 * 1024.0):F1} MB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):F2} GB/s");
    }

    public static string FormatBytesSize(double numBytes)
    {
        if (numBytes < 1024.0 * 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{numBytes / 1024.0:F0} KB");
        }

        if (numBytes < 1024.0 * 1024.0 * 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{numBytes / (1024.0 * 1024.0):F0} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{numBytes / (1024.0 * 1024.0 * 1024.0):F1} GB");
    }

    public static string GetTempHexColor(double tempVal)
    {
        if (tempVal < 55.0)
        {
            return "#10b981";
        }

        return tempVal < 75.0 ? "#f59e0b" : "#ef4444";
    }

    public static Color GetTempColor(double tempVal)
    {
        if (tempVal < 55.0)
        {
            return TempGreenColor;
        }

        return tempVal < 75.0 ? TempAmberColor : TempRedColor;
    }

    public static SolidColorBrush GetTempBrush(double tempVal)
    {
        if (tempVal < 55.0)
        {
            return TempGreenBrush;
        }

        return tempVal < 75.0 ? TempAmberBrush : TempRedBrush;
    }
}
