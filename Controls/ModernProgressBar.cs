using System.Windows;
using System.Windows.Media;

namespace PCMonitorWidget.Controls;

/// <summary>
/// Barra de progresso fina com cantos arredondados.
/// </summary>
public sealed class ModernProgressBar : FrameworkElement
{
    private static readonly SolidColorBrush TrackBrush = CreateFrozenBrush(Color.FromArgb(160, 42, 45, 58));

    private double _value;
    private SolidColorBrush _fillBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xbd, 0xf8));

    public ModernProgressBar()
    {
        Height = 4;
        SnapsToDevicePixels = true;
    }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0.0, 100.0);
            InvalidateVisual();
        }
    }

    public void SetColorHex(string hex)
    {
        if (ColorConverter.ConvertFromString(hex) is Color c)
        {
            _fillBrush = CreateFrozenBrush(c);
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        double radius = h / 2.0;
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, 0, w, h), radius, radius);

        double fillW = (_value / 100.0) * w;
        if (fillW >= 1.0)
        {
            dc.DrawRoundedRectangle(_fillBrush, null, new Rect(0, 0, fillW, h), radius, radius);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
