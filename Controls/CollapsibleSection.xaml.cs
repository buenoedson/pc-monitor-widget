using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCMonitorWidget.Controls;

public partial class CollapsibleSection : UserControl
{
    private bool _collapsible = true;
    private bool _isExpanded;
    private bool _hasSparkline;

    public CollapsibleSection()
    {
        InitializeComponent();
    }

    public void Configure(
        string badgeText,
        string badgeColorHex = "#38bdf8",
        bool hasSparkline = false,
        string sparklineColorHex = "#38bdf8",
        bool startExpanded = false,
        bool collapsible = true)
    {
        _collapsible = collapsible;
        _isExpanded = collapsible && startExpanded;
        _hasSparkline = hasSparkline;

        LblBadge.Text = $" {badgeText} ";
        if (ColorConverter.ConvertFromString(badgeColorHex) is Color badgeColor)
        {
            var brush = new SolidColorBrush(badgeColor);
            brush.Freeze();
            LblBadge.Foreground = brush;
        }

        if (hasSparkline)
        {
            Sparkline.SetColorHex(sparklineColorHex);
            Sparkline.Visibility = Visibility.Visible;
            ProgressBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ProgressBar.SetColorHex(badgeColorHex);
            ProgressBar.Visibility = Visibility.Visible;
            Sparkline.Visibility = Visibility.Collapsed;
        }

        LblArrow.Visibility = collapsible ? Visibility.Visible : Visibility.Collapsed;
        HeaderBorder.Cursor = collapsible ? Cursors.Hand : Cursors.Arrow;
        ApplyExpandedState();
    }

    public void SetBadgeText(string text)
    {
        LblBadge.Text = $" {text} ";
    }

    public void ConfigureSparklineRange(
        double minValue,
        double maxValue,
        int maxPoints = 35,
        bool seedOnFirstValue = false,
        bool showReferenceLines = false)
    {
        Sparkline.ConfigureRange(minValue, maxValue, maxPoints, seedOnFirstValue, showReferenceLines);
    }

    public void AddBodyElement(UIElement element)
    {
        if (element is FrameworkElement fe && fe.Margin == new Thickness(0))
        {
            fe.Margin = new Thickness(0, 0, 0, 4);
        }
        BodyContainer.Children.Add(element);
    }

    public void SetData(
        string mainText,
        string percentText,
        double valForBar,
        string? tempText = null,
        Brush? tempBrush = null)
    {
        LblMain.Text = mainText;
        LblPercent.Text = percentText;

        if (!string.IsNullOrEmpty(tempText))
        {
            LblTemp.Text = tempText;
            if (tempBrush is not null)
            {
                LblTemp.Foreground = tempBrush;
            }
            LblTemp.Visibility = Visibility.Visible;
        }
        else
        {
            LblTemp.Visibility = Visibility.Collapsed;
        }

        if (_hasSparkline)
        {
            Sparkline.AddValue(valForBar);
        }
        else
        {
            ProgressBar.Value = valForBar;
        }
    }

    private void HeaderBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_collapsible)
        {
            return;
        }

        _isExpanded = !_isExpanded;
        ApplyExpandedState();
        e.Handled = true;
    }

    private void ApplyExpandedState()
    {
        LblArrow.Text = _isExpanded ? "▾" : "▸";
        BodyContainer.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
    }
}
