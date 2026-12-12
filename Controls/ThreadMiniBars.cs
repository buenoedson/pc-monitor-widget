using System.Windows;
using System.Windows.Media;

namespace PCMonitorWidget.Controls;

/// <summary>
/// Barra horizontal com mini medidores verticais para cada thread/núcleo lógico.
/// </summary>
public sealed class ThreadMiniBars : FrameworkElement
{
    private static readonly SolidColorBrush TrackBrush = CreateFrozenBrush(Color.FromArgb(180, 40, 44, 56));
    private static readonly SolidColorBrush BlueBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xbd, 0xf8));
    private static readonly SolidColorBrush AmberBrush = CreateFrozenBrush(Color.FromRgb(0xf5, 0x9e, 0x0b));
    private static readonly SolidColorBrush RedBrush = CreateFrozenBrush(Color.FromRgb(0xef, 0x44, 0x44));

    private double[] _values = new double[12];

    public ThreadMiniBars()
    {
        Height = 18;
        SnapsToDevicePixels = true;
    }

    public void SetThreadCount(int threadCount)
    {
        int count = Math.Max(1, threadCount);
        if (_values.Length != count)
        {
            _values = new double[count];
            InvalidateVisual();
        }
    }

    public void SetValues(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        if (_values.Length != values.Count)
        {
            _values = new double[values.Count];
        }

        for (int i = 0; i < values.Count; i++)
        {
            _values[i] = Math.Clamp(values[i], 0.0, 100.0);
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        int count = _values.Length;
        if (w <= 0 || h <= 0 || count == 0)
        {
            return;
        }

        const double spacing = 4.0;
        double barWidth = Math.Max(3.0, (w - (count - 1) * spacing) / count);

        for (int i = 0; i < count; i++)
        {
            double x = i * (barWidth + spacing);
            double val = _values[i];

            dc.DrawRoundedRectangle(TrackBrush, null, new Rect(x, 0, barWidth, h), 2, 2);

            double fillH = (val / 100.0) * h;
            if (fillH >= 1.0)
            {
                double y = h - fillH;
                SolidColorBrush fillBrush = val > 85.0
                    ? RedBrush
                    : val > 60.0
                        ? AmberBrush
                        : BlueBrush;

                dc.DrawRoundedRectangle(fillBrush, null, new Rect(x, y, barWidth, fillH), 2, 2);
            }
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
