using System.Windows;
using System.Windows.Media;

namespace PCMonitorWidget.Controls;

/// <summary>
/// Mini gráfico de linha histórico contínuo com preenchimento em gradiente e escala configurável.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    private static readonly Pen ReferenceLinePen = CreateReferencePen();

    private readonly Queue<double> _history;
    private int _maxPoints = 35;
    private double _minValue;
    private double _maxValue = 100.0;
    private bool _seedOnFirstValue;
    private bool _hasSeeded;
    private bool _showReferenceLines;

    private Color _lineColor = Color.FromRgb(0x38, 0xbd, 0xf8);
    private Pen _linePen;
    private LinearGradientBrush _fillBrush;

    public SparklineControl()
    {
        _history = new Queue<double>(Enumerable.Repeat(0.0, _maxPoints));
        Height = 18;
        SnapsToDevicePixels = true;
        _linePen = CreatePen(_lineColor);
        _fillBrush = CreateFillBrush(_lineColor);
    }

    public Color LineColor
    {
        get => _lineColor;
        set
        {
            if (_lineColor == value)
            {
                return;
            }

            _lineColor = value;
            _linePen = CreatePen(value);
            _fillBrush = CreateFillBrush(value);
            InvalidateVisual();
        }
    }

    public void ConfigureRange(
        double minValue,
        double maxValue,
        int maxPoints = 35,
        bool seedOnFirstValue = false,
        bool showReferenceLines = false)
    {
        _minValue = minValue;
        _maxValue = Math.Max(minValue + 1.0, maxValue);
        _maxPoints = Math.Max(2, maxPoints);
        _seedOnFirstValue = seedOnFirstValue;
        _hasSeeded = false;
        _showReferenceLines = showReferenceLines;

        _history.Clear();
        if (!seedOnFirstValue)
        {
            for (int i = 0; i < _maxPoints; i++)
            {
                _history.Enqueue(_minValue);
            }
        }

        InvalidateVisual();
    }

    public void SetColorHex(string hex)
    {
        if (ColorConverter.ConvertFromString(hex) is Color c)
        {
            LineColor = c;
        }
    }

    public void AddValue(double value)
    {
        double normalized = _seedOnFirstValue
            ? Math.Max(_minValue, value)
            : Math.Clamp(value, _minValue, _maxValue);

        if (_seedOnFirstValue && !_hasSeeded)
        {
            _history.Clear();
            for (int i = 0; i < _maxPoints; i++)
            {
                _history.Enqueue(normalized);
            }
            _hasSeeded = true;
            InvalidateVisual();
            return;
        }

        while (_history.Count >= _maxPoints)
        {
            _history.Dequeue();
        }

        _history.Enqueue(normalized);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0 || _history.Count < 2)
        {
            return;
        }

        double[] points = _history.ToArray();
        double effectiveMax = _maxValue;
        if (_seedOnFirstValue)
        {
            for (int i = 0; i < points.Length; i++)
            {
                if (points[i] > effectiveMax)
                {
                    effectiveMax = points[i];
                }
            }
        }

        double range = Math.Max(1.0, effectiveMax - _minValue);
        double stepX = w / (_maxPoints - 1);

        if (_showReferenceLines)
        {
            DrawReferenceLine(dc, w, h, 55.0, range);
            DrawReferenceLine(dc, w, h, 75.0, range);
        }

        var lineGeo = new StreamGeometry();
        using (StreamGeometryContext ctx = lineGeo.Open())
        {
            double firstNorm = Math.Clamp((points[0] - _minValue) / range, 0.0, 1.0);
            double firstY = h - (firstNorm * (h - 4.0)) - 2.0;
            ctx.BeginFigure(new Point(0, firstY), isFilled: false, isClosed: false);
            for (int i = 1; i < points.Length; i++)
            {
                double x = i * stepX;
                double norm = Math.Clamp((points[i] - _minValue) / range, 0.0, 1.0);
                double y = h - (norm * (h - 4.0)) - 2.0;
                ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
            }
        }
        lineGeo.Freeze();

        var fillGeo = new StreamGeometry();
        using (StreamGeometryContext ctx = fillGeo.Open())
        {
            double firstNorm = Math.Clamp((points[0] - _minValue) / range, 0.0, 1.0);
            double firstY = h - (firstNorm * (h - 4.0)) - 2.0;
            ctx.BeginFigure(new Point(0, firstY), isFilled: true, isClosed: true);
            for (int i = 1; i < points.Length; i++)
            {
                double x = i * stepX;
                double norm = Math.Clamp((points[i] - _minValue) / range, 0.0, 1.0);
                double y = h - (norm * (h - 4.0)) - 2.0;
                ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: true);
            }
            double lastX = (points.Length - 1) * stepX;
            ctx.LineTo(new Point(lastX, h), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(0, h), isStroked: false, isSmoothJoin: false);
        }
        fillGeo.Freeze();

        dc.DrawGeometry(_fillBrush, null, fillGeo);
        dc.DrawGeometry(null, _linePen, lineGeo);
    }

    private void DrawReferenceLine(DrawingContext dc, double w, double h, double refVal, double range)
    {
        if (refVal <= _minValue || refVal >= _minValue + range)
        {
            return;
        }

        double norm = (refVal - _minValue) / range;
        double y = h - (norm * (h - 4.0)) - 2.0;
        dc.DrawLine(ReferenceLinePen, new Point(0, y), new Point(w, y));
    }

    private static Pen CreateReferencePen()
    {
        var brush = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        brush.Freeze();
        var pen = new Pen(brush, 0.8);
        pen.Freeze();
        return pen;
    }

    private static Pen CreatePen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 1.6);
        pen.Freeze();
        return pen;
    }

    private static LinearGradientBrush CreateFillBrush(Color color)
    {
        var top = Color.FromArgb(60, color.R, color.G, color.B);
        var bot = Color.FromArgb(5, color.R, color.G, color.B);
        var grad = new LinearGradientBrush(top, bot, new Point(0, 0), new Point(0, 1));
        grad.Freeze();
        return grad;
    }
}
