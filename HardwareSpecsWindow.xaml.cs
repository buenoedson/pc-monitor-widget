using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCMonitorWidget.Models;
using PCMonitorWidget.Services;

namespace PCMonitorWidget;

public partial class HardwareSpecsWindow : Window
{
    private static readonly SolidColorBrush CardBackground = CreateFrozenBrush(Color.FromArgb(153, 26, 29, 39));
    private static readonly SolidColorBrush CardBorder = CreateFrozenBrush(Color.FromArgb(20, 255, 255, 255));
    private static readonly SolidColorBrush TitleBrush = CreateFrozenBrush(Color.FromRgb(0xf1, 0xf5, 0xf9));
    private static readonly SolidColorBrush SubtitleBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));
    private static readonly SolidColorBrush FieldLabelBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));
    private static readonly SolidColorBrush FieldValueBrush = CreateFrozenBrush(Color.FromRgb(0xe2, 0xe8, 0xf0));
    private static readonly SolidColorBrush CopySuccessBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xc5, 0x5e));
    private static readonly SolidColorBrush DefaultBtnBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));

    private readonly Action<HardwareSpecsReport> _onReportCollected;
    private readonly DispatcherTimer _copyResetTimer;
    private CancellationTokenSource? _loadCts;
    private HardwareSpecsReport? _currentReport;

    public HardwareSpecsWindow(HardwareSpecsReport? cachedReport, Action<HardwareSpecsReport> onReportCollected)
    {
        _onReportCollected = onReportCollected;
        InitializeComponent();

        _copyResetTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            BtnCopy.Content = "Copiar";
            BtnCopy.Foreground = DefaultBtnBrush;
        };

        if (cachedReport is not null)
        {
            RenderReport(cachedReport);
        }
        else
        {
            _ = LoadSpecsAsync();
        }
    }

    private async Task LoadSpecsAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CancellationToken ct = _loadCts.Token;

        BtnRefresh.IsEnabled = false;
        BtnCopy.IsEnabled = false;
        LoadingPanel.Visibility = Visibility.Visible;
        GroupsPanel.Visibility = Visibility.Collapsed;
        LblFooter.Text = "Coletando informações de hardware...";

        try
        {
            HardwareSpecsReport report = await HardwareSpecsCollector.CollectAsync(ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _onReportCollected(report);
            RenderReport(report);
        }
        catch (OperationCanceledException)
        {
            // Janela fechada ou nova atualização iniciada
        }
        catch (Exception ex)
        {
            LblFooter.Text = $"Falha ao coletar especificações: {ex.Message}";
            LoadingPanel.Visibility = Visibility.Collapsed;
        }
        finally
        {
            BtnRefresh.IsEnabled = true;
            BtnCopy.IsEnabled = _currentReport is not null;
        }
    }

    private void RenderReport(HardwareSpecsReport report)
    {
        _currentReport = report;
        GroupsPanel.Children.Clear();

        foreach (SpecGroup group in report.Groups)
        {
            Brush accentBrush = ParseFrozenBrush(group.AccentColorHex, DefaultBtnBrush);

            var groupHeader = new TextBlock
            {
                Text = group.Category,
                Foreground = accentBrush,
                FontSize = 10,
                FontWeight = FontWeights.ExtraBold,
                Margin = new Thickness(2, 6, 0, 4)
            };
            GroupsPanel.Children.Add(groupHeader);

            foreach (SpecItem item in group.Items)
            {
                GroupsPanel.Children.Add(BuildItemCard(item));
            }
        }

        LoadingPanel.Visibility = Visibility.Collapsed;
        GroupsPanel.Visibility = Visibility.Visible;
        BtnCopy.IsEnabled = true;

        int totalItems = report.Groups.Sum(g => g.Items.Count);
        LblFooter.Text = $"Atualizado às {report.CollectedAt:HH:mm:ss} · {report.Groups.Count} categorias · {totalItems} item(ns) · Esc p/ fechar";
    }

    private static Border BuildItemCard(SpecItem item)
    {
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = item.Title,
            Foreground = TitleBrush,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(item.Subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = item.Subtitle,
                Foreground = SubtitleBrush,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 4)
            });
        }
        else if (item.Fields.Count > 0)
        {
            stack.Children.Add(new Border { Height = 4 });
        }

        if (item.Fields.Count > 0)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int r = 0; r < item.Fields.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                SpecField field = item.Fields[r];

                var lbl = new TextBlock
                {
                    Text = field.Label,
                    Foreground = FieldLabelBrush,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 8, 2)
                };
                Grid.SetRow(lbl, r);
                Grid.SetColumn(lbl, 0);

                var val = new TextBlock
                {
                    Text = field.Value,
                    Foreground = FieldValueBrush,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                Grid.SetRow(val, r);
                Grid.SetColumn(val, 1);

                grid.Children.Add(lbl);
                grid.Children.Add(val);
            }

            stack.Children.Add(grid);
        }

        return new Border
        {
            Background = CardBackground,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
            Child = stack
        };
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_currentReport is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(_currentReport.ToPlainText());
            BtnCopy.Content = "✓ Copiado";
            BtnCopy.Foreground = CopySuccessBrush;
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch (Exception ex)
        {
            LblFooter.Text = $"Falha ao copiar: {ex.Message}";
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => _ = LoadSpecsAsync();

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    // --- Redimensionamento em 8 direções ---
    private void ResizeLeft_DragDelta(object sender, DragDeltaEventArgs e) => AdjustHorizontal(left: true, e.HorizontalChange);
    private void ResizeRight_DragDelta(object sender, DragDeltaEventArgs e) => AdjustHorizontal(left: false, e.HorizontalChange);
    private void ResizeTop_DragDelta(object sender, DragDeltaEventArgs e) => AdjustVertical(top: true, e.VerticalChange);
    private void ResizeBottom_DragDelta(object sender, DragDeltaEventArgs e) => AdjustVertical(top: false, e.VerticalChange);

    private void ResizeTopLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        AdjustHorizontal(left: true, e.HorizontalChange);
        AdjustVertical(top: true, e.VerticalChange);
    }

    private void ResizeTopRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        AdjustHorizontal(left: false, e.HorizontalChange);
        AdjustVertical(top: true, e.VerticalChange);
    }

    private void ResizeBottomLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        AdjustHorizontal(left: true, e.HorizontalChange);
        AdjustVertical(top: false, e.VerticalChange);
    }

    private void ResizeBottomRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        AdjustHorizontal(left: false, e.HorizontalChange);
        AdjustVertical(top: false, e.VerticalChange);
    }

    private void AdjustHorizontal(bool left, double delta)
    {
        if (left)
        {
            double newWidth = Math.Max(MinWidth, Width - delta);
            double appliedDelta = Width - newWidth;
            Left += appliedDelta;
            Width = newWidth;
        }
        else
        {
            Width = Math.Max(MinWidth, Width + delta);
        }
    }

    private void AdjustVertical(bool top, double delta)
    {
        if (top)
        {
            double newHeight = Math.Max(MinHeight, Height - delta);
            double appliedDelta = Height - newHeight;
            Top += appliedDelta;
            Height = newHeight;
        }
        else
        {
            Height = Math.Max(MinHeight, Height + delta);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _copyResetTimer.Stop();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        base.OnClosed(e);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush ParseFrozenBrush(string hex, Brush fallback)
    {
        if (ColorConverter.ConvertFromString(hex) is Color c)
        {
            return CreateFrozenBrush(c);
        }

        return fallback;
    }
}
