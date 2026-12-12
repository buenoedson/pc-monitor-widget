using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCMonitorWidget.Services;

namespace PCMonitorWidget.Controls;

/// <summary>
/// Card reutilizável de temperatura por componente/sensor com histórico em gráfico sparkline e mín/máx.
/// </summary>
public sealed class TemperatureGraphItem : Border
{
    private static readonly Brush DefaultRowBrush = CreateFrozenBrush(Color.FromArgb(102, 30, 33, 44));
    private static readonly Brush HoverRowBrush = CreateFrozenBrush(Color.FromArgb(31, 244, 63, 94));
    private static readonly Brush TitleBrush = CreateFrozenBrush(Color.FromRgb(0xcb, 0xd5, 0xe1));
    private static readonly Brush MutedTitleBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));
    private static readonly Brush RangeBrush = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8b));

    private readonly TextBlock _lblTitle;
    private readonly TextBlock _lblRange;
    private readonly TextBlock _lblValue;
    private readonly SparklineControl _sparkline;

    private double? _minTemp;
    private double? _maxTemp;

    public TemperatureGraphItem(string initialTitle = "")
    {
        CornerRadius = new CornerRadius(5);
        Background = DefaultRowBrush;
        Padding = new Thickness(6, 4, 6, 4);
        Margin = new Thickness(0, 0, 0, 4);

        MouseEnter += (_, _) => Background = HoverRowBrush;
        MouseLeave += (_, _) => Background = DefaultRowBrush;

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _lblTitle = new TextBlock
        {
            Text = initialTitle,
            Foreground = TitleBrush,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 6, 0)
        };
        Grid.SetColumn(_lblTitle, 0);

        _lblRange = new TextBlock
        {
            Foreground = RangeBrush,
            FontSize = 9,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(_lblRange, 1);

        _lblValue = new TextBlock
        {
            Text = "--",
            Foreground = MutedTitleBrush,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(_lblValue, 2);

        headerGrid.Children.Add(_lblTitle);
        headerGrid.Children.Add(_lblRange);
        headerGrid.Children.Add(_lblValue);

        _sparkline = new SparklineControl
        {
            Height = 22,
            Margin = new Thickness(0, 3, 0, 0)
        };
        _sparkline.ConfigureRange(
            minValue: 20.0,
            maxValue: 100.0,
            maxPoints: 60,
            seedOnFirstValue: true,
            showReferenceLines: true);

        var stack = new StackPanel();
        stack.Children.Add(headerGrid);
        stack.Children.Add(_sparkline);
        Child = stack;
    }

    public void UpdateTemperature(double tempC, string? title = null, string? tooltipPrefix = null)
    {
        if (!string.IsNullOrEmpty(title))
        {
            _lblTitle.Text = title;
        }

        _lblTitle.Foreground = TitleBrush;
        _lblTitle.FontSize = 11;
        _lblTitle.TextWrapping = TextWrapping.NoWrap;
        _lblTitle.TextTrimming = TextTrimming.CharacterEllipsis;

        _minTemp = _minTemp is null ? tempC : Math.Min(_minTemp.Value, tempC);
        _maxTemp = _maxTemp is null ? tempC : Math.Max(_maxTemp.Value, tempC);

        _lblRange.Text = string.Create(CultureInfo.InvariantCulture, $"{_minTemp.Value:F0}–{_maxTemp.Value:F0}°");
        _lblRange.Visibility = Visibility.Visible;

        _lblValue.Text = string.Create(CultureInfo.InvariantCulture, $"{tempC:F1}°C");
        _lblValue.Foreground = Formatters.GetTempBrush(tempC);

        _sparkline.LineColor = Formatters.GetTempColor(tempC);
        _sparkline.AddValue(tempC);
        _sparkline.Visibility = Visibility.Visible;

        string stats = string.Create(
            CultureInfo.InvariantCulture,
            $"Atual: {tempC:F1}°C · Mín: {_minTemp.Value:F1}°C · Máx: {_maxTemp.Value:F1}°C");
        ToolTip = string.IsNullOrWhiteSpace(tooltipPrefix) ? stats : $"{tooltipPrefix}\n{stats}";
    }

    public void SetUnavailable(string message)
    {
        _lblTitle.Text = message;
        _lblTitle.Foreground = MutedTitleBrush;
        _lblTitle.FontSize = 10;
        _lblTitle.TextWrapping = TextWrapping.Wrap;
        _lblTitle.TextTrimming = TextTrimming.None;

        _lblValue.Text = "--";
        _lblValue.Foreground = MutedTitleBrush;
        _lblRange.Visibility = Visibility.Collapsed;
        _sparkline.Visibility = Visibility.Collapsed;
        ToolTip = null;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
