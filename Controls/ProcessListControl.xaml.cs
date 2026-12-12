using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Controls;

public partial class ProcessListControl : UserControl
{
    private sealed class RowState
    {
        public Border Container { get; }
        public TextBlock NameBlock { get; }
        public TextBlock ValueBlock { get; }
        public int Pid { get; set; }
        public string ProcName { get; set; } = "...";

        public RowState(Border container, TextBlock nameBlock, TextBlock valueBlock)
        {
            Container = container;
            NameBlock = nameBlock;
            ValueBlock = valueBlock;
        }
    }

    private readonly List<RowState> _rows = new(5);
    private Brush _hoverBrush = CreateFrozenBrush(Color.FromArgb(38, 56, 189, 248));
    private static readonly Brush DefaultRowBrush = CreateFrozenBrush(Color.FromArgb(102, 30, 33, 44));
    private static readonly Brush NameBrush = CreateFrozenBrush(Color.FromRgb(0xcb, 0xd5, 0xe1));
    private static readonly Brush ValueBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));

    public event Action<int, string>? KillRequested;

    public ProcessListControl()
    {
        InitializeComponent();
        BuildRows();
    }

    public void Configure(string title, string accentColorHex, string? tooltip = null)
    {
        LblHeader.Text = title;
        if (ColorConverter.ConvertFromString(accentColorHex) is Color accent)
        {
            var titleBrush = new SolidColorBrush(accent);
            titleBrush.Freeze();
            LblHeader.Foreground = titleBrush;

            _hoverBrush = CreateFrozenBrush(Color.FromArgb(38, accent.R, accent.G, accent.B));
        }

        if (!string.IsNullOrWhiteSpace(tooltip))
        {
            LblHeader.ToolTip = tooltip;
            ToolTip = tooltip;
        }
    }

    public void UpdateProcesses(IReadOnlyList<ProcessMetricItem> procs)
    {
        if (procs.Count == 0)
        {
            UpdateRow(_rows[0], 0, "Sem atividade", "--");
            _rows[0].Container.Visibility = Visibility.Visible;
            for (int i = 1; i < _rows.Count; i++)
            {
                _rows[i].Container.Visibility = Visibility.Collapsed;
            }
            return;
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            if (i < procs.Count)
            {
                ProcessMetricItem p = procs[i];
                UpdateRow(_rows[i], p.Pid, p.Name, p.ValueText);
                _rows[i].Container.Visibility = Visibility.Visible;
            }
            else
            {
                _rows[i].Container.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static void UpdateRow(RowState row, int pid, string name, string valueText)
    {
        row.Pid = pid;
        row.ProcName = name;
        row.NameBlock.Text = name;
        row.ValueBlock.Text = valueText;
    }

    private void BuildRows()
    {
        for (int i = 0; i < 5; i++)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = "...",
                Foreground = NameBrush,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(nameBlock, 0);

            var valueBlock = new TextBlock
            {
                Text = "--",
                Foreground = ValueBrush,
                FontSize = 11,
                FontFamily = new FontFamily("Consolas, Courier New, monospace"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(valueBlock, 1);

            grid.Children.Add(nameBlock);
            grid.Children.Add(valueBlock);

            var border = new Border
            {
                Height = 22,
                CornerRadius = new CornerRadius(4),
                Background = DefaultRowBrush,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 0, 3),
                Child = grid
            };

            var rowState = new RowState(border, nameBlock, valueBlock);
            border.MouseEnter += (_, _) => border.Background = _hoverBrush;
            border.MouseLeave += (_, _) => border.Background = DefaultRowBrush;
            border.MouseRightButtonUp += (_, e) =>
            {
                if (rowState.Pid <= 0)
                {
                    return;
                }

                // Captura por valor no momento da abertura do menu para evitar race condition entre ticks
                int targetPid = rowState.Pid;
                string targetName = rowState.ProcName;

                var menu = new ContextMenu
                {
                    Style = (Style)Application.Current.FindResource("DarkContextMenu")
                };
                var killItem = new MenuItem
                {
                    Header = $"Finalizar tarefa ({targetName} · PID {targetPid})",
                    Style = (Style)Application.Current.FindResource("DarkMenuItemDanger")
                };
                killItem.Click += (_, _) => KillRequested?.Invoke(targetPid, targetName);
                menu.Items.Add(killItem);
                menu.PlacementTarget = border;
                menu.IsOpen = true;
                e.Handled = true;
            };

            _rows.Add(rowState);
            RowsPanel.Children.Add(border);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
