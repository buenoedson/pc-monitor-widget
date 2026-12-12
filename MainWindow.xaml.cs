using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCMonitorWidget.Controls;
using PCMonitorWidget.Models;
using PCMonitorWidget.Services;

namespace PCMonitorWidget;

public partial class MainWindow : Window
{
    private const string DefaultActionStatus = "botão direito num processo p/ finalizar";

    private static readonly SolidColorBrush DefaultStatusBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xbd, 0xf8));
    private static readonly SolidColorBrush SuccessStatusBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xc5, 0x5e));
    private static readonly SolidColorBrush ErrorStatusBrush = CreateFrozenBrush(Color.FromRgb(0xef, 0x44, 0x44));
    private static readonly SolidColorBrush MutedBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xa3, 0xb8));

    private static readonly SolidColorBrush PinActiveBg = CreateFrozenBrush(Color.FromArgb(51, 56, 189, 248));
    private static readonly SolidColorBrush PinActiveFg = CreateFrozenBrush(Color.FromRgb(0x38, 0xbd, 0xf8));
    private static readonly SolidColorBrush PinActiveBorder = CreateFrozenBrush(Color.FromArgb(102, 56, 189, 248));
    private static readonly SolidColorBrush PinInactiveFg = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8b));

    private readonly MetricsCollector _collector;
    private readonly int _intervalMs;
    private readonly AppConfig _config;
    private readonly DispatcherTimer _statusResetTimer;
    private readonly CancellationTokenSource _cts = new();

    private readonly Dictionary<string, (CollapsibleSection Section, TemperatureGraphItem TempGraph)> _diskSections =
        new(StringComparer.OrdinalIgnoreCase);

    private TextBlock _lblCpuDetail = null!;
    private TemperatureGraphItem _cpuTempGraph = null!;
    private ThreadMiniBars _threadBars = null!;
    private ProcessListControl _cpuProcessList = null!;
    private TemperatureGraphItem _gpuTempGraph = null!;
    private ProcessListControl _gpuProcessList = null!;
    private ProcessListControl _ramProcessList = null!;
    private ProcessListControl _diskProcessList = null!;
    private ProcessListControl _netProcessList = null!;
    private DetailedTemperaturesControl _detailedTemps = null!;

    private bool _isPinned;
    private bool _isClosing;
    private double _netPeakBps = 65536.0;
    private double _diskPeakBps = 1048576.0;
    private HardwareSpecsWindow? _specsWindow;
    private HardwareSpecsReport? _cachedSpecs;

    public MainWindow(MetricsCollector collector, int intervalMs, AppConfig config)
    {
        _collector = collector;
        _intervalMs = Math.Max(250, intervalMs);
        _config = config;
        _isPinned = config.IsPinned;

        InitializeComponent();

        Width = Math.Max(MinWidth, config.Width);
        Height = Math.Max(MinHeight, config.Height);
        Topmost = _isPinned;
        UpdatePinButtonVisual();

        _statusResetTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        _statusResetTimer.Tick += (_, _) =>
        {
            _statusResetTimer.Stop();
            ResetActionStatus();
        };

        ConfigureSections();
        StartWorkerLoop();
    }

    private void ConfigureSections()
    {
        // CPU
        SecCpu.Configure("CPU", "#38bdf8", hasSparkline: true, sparklineColorHex: "#38bdf8", startExpanded: true, collapsible: true);
        _lblCpuDetail = new TextBlock
        {
            Text = "Carregando especificações...",
            Foreground = MutedBrush,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 4)
        };
        SecCpu.AddBodyElement(_lblCpuDetail);

        _cpuTempGraph = new TemperatureGraphItem("Temperatura da CPU");
        _cpuTempGraph.SetUnavailable($"Temperatura da CPU: aguardando o LibreHardwareMonitor (porta {_collector.LhmPort}).");
        SecCpu.AddBodyElement(_cpuTempGraph);

        _threadBars = new ThreadMiniBars();
        _threadBars.SetThreadCount(_collector.LogicalThreads);
        _threadBars.Margin = new Thickness(0, 0, 0, 4);
        SecCpu.AddBodyElement(_threadBars);

        _cpuProcessList = new ProcessListControl();
        _cpuProcessList.Configure("TOP 5 PROCESSOS · CPU", "#38bdf8");
        _cpuProcessList.KillRequested += HandleKillProcess;
        SecCpu.AddBodyElement(_cpuProcessList);

        // GPU
        SecGpu.Configure("GPU", "#10b981", hasSparkline: true, sparklineColorHex: "#10b981", startExpanded: false, collapsible: true);
        _gpuTempGraph = new TemperatureGraphItem("Temperatura da GPU")
        {
            Visibility = Visibility.Collapsed
        };
        SecGpu.AddBodyElement(_gpuTempGraph);

        _gpuProcessList = new ProcessListControl();
        _gpuProcessList.Configure("TOP 5 PROCESSOS · GPU", "#10b981");
        _gpuProcessList.KillRequested += HandleKillProcess;
        SecGpu.AddBodyElement(_gpuProcessList);

        // RAM
        SecRam.Configure("RAM", "#a855f7", hasSparkline: false, startExpanded: false, collapsible: true);
        _ramProcessList = new ProcessListControl();
        _ramProcessList.Configure("TOP 5 PROCESSOS · RAM", "#a855f7");
        _ramProcessList.KillRequested += HandleKillProcess;
        SecRam.AddBodyElement(_ramProcessList);

        // DISCO I/O
        SecDiskProcs.Configure("DISCO I/O", "#f59e0b", hasSparkline: false, startExpanded: false, collapsible: true);
        _diskProcessList = new ProcessListControl();
        _diskProcessList.Configure("TOP 5 PROCESSOS · DISCO", "#f59e0b");
        _diskProcessList.KillRequested += HandleKillProcess;
        SecDiskProcs.AddBodyElement(_diskProcessList);

        // REDE
        SecNet.Configure("REDE", "#06b6d4", hasSparkline: true, sparklineColorHex: "#06b6d4", startExpanded: false, collapsible: true);
        _netProcessList = new ProcessListControl();
        _netProcessList.Configure(
            "TOP 5 PROCESSOS · REDE (est.)",
            "#06b6d4",
            "Estimativa baseada em I/O de sockets ativos (TCP/UDP) e conexões; contagem exata por pacote exige ETW/Administrador.");
        _netProcessList.KillRequested += HandleKillProcess;
        SecNet.AddBodyElement(_netProcessList);

        // TEMPERATURAS
        SecTemp.Configure("TEMPERATURAS", "#f43f5e", hasSparkline: true, sparklineColorHex: "#f43f5e", startExpanded: false, collapsible: true);
        SecTemp.ConfigureSparklineRange(20.0, 100.0, maxPoints: 60, seedOnFirstValue: true, showReferenceLines: true);
        _detailedTemps = new DetailedTemperaturesControl();
        _detailedTemps.SetLhmPort(_collector.LhmPort);
        SecTemp.AddBodyElement(_detailedTemps);
    }

    private void StartWorkerLoop()
    {
        CancellationToken token = _cts.Token;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_intervalMs));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    MetricsSnapshot snapshot = await _collector.CollectAsync(token);
                    await Dispatcher.InvokeAsync(() => UpdateMetrics(snapshot), DispatcherPriority.Normal, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"WARNING [MainWindow] Erro durante coleta de métricas: {ex.Message}");
                }

                try
                {
                    if (!await timer.WaitForNextTickAsync(token))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private void UpdateMetrics(MetricsSnapshot data)
    {
        // 1. CPU
        CpuMetrics cpu = data.Cpu;
        string? cpuTempStr = cpu.Temp is not null ? $"{(int)Math.Round(cpu.Temp.Value)}°C" : null;
        Brush? cpuTempBrush = cpu.Temp is not null ? Formatters.GetTempBrush(cpu.Temp.Value) : null;

        SecCpu.SetData(
            mainText: string.Create(CultureInfo.InvariantCulture, $"{cpu.Name} {cpu.ClockGhz:F2} GHz"),
            percentText: $"{cpu.Percent}%",
            valForBar: cpu.Percent,
            tempText: cpuTempStr,
            tempBrush: cpuTempBrush);

        _lblCpuDetail.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"Clock {cpu.ClockGhz:F2} GHz · {cpu.Cores} núcleos / {cpu.Threads} threads");

        if (cpu.Temp is not null)
        {
            string srcLabel = !string.IsNullOrEmpty(cpu.TempSource) ? $" ({cpu.TempSource})" : string.Empty;
            _cpuTempGraph.UpdateTemperature(cpu.Temp.Value, $"Temperatura da CPU{srcLabel}");
        }
        else
        {
            _cpuTempGraph.SetUnavailable($"Temperatura da CPU: aguardando o LibreHardwareMonitor (porta {_collector.LhmPort}).");
        }

        _threadBars.SetValues(cpu.PerCore);
        _cpuProcessList.UpdateProcesses(data.TopCpuProcesses);

        // 2. GPU
        GpuMetrics gpu = data.Gpu;
        string? gpuTempStr = gpu.GpuTemp > 0.0 ? $"{(int)Math.Round(gpu.GpuTemp)}°C" : null;
        Brush? gpuTempBrush = gpu.GpuTemp > 0.0 ? Formatters.GetTempBrush(gpu.GpuTemp) : null;
        string gpuMain = string.Create(
            CultureInfo.InvariantCulture,
            $"{gpu.Name} VRAM {gpu.VramUsedGb:F1}/{gpu.VramTotalGb:F0} GB");

        SecGpu.SetData(
            mainText: gpuMain,
            percentText: $"{(int)gpu.GpuPercent}%",
            valForBar: gpu.GpuPercent,
            tempText: gpuTempStr,
            tempBrush: gpuTempBrush);

        if (gpu.GpuTemp > 0.0)
        {
            _gpuTempGraph.Visibility = Visibility.Visible;
            _gpuTempGraph.UpdateTemperature(gpu.GpuTemp, $"Temperatura · {gpu.Name}");
        }
        else
        {
            _gpuTempGraph.Visibility = Visibility.Collapsed;
        }

        _gpuProcessList.UpdateProcesses(data.TopGpuProcesses);

        // 3. RAM
        RamMetrics ram = data.Ram;
        SecRam.SetData(
            mainText: string.Create(CultureInfo.InvariantCulture, $"{ram.UsedGb:F1} / {ram.TotalGb:F1} GB"),
            percentText: $"{ram.Percent}%",
            valForBar: ram.Percent);
        _ramProcessList.UpdateProcesses(data.TopRamProcesses);

        // 4. Discos físicos dinâmicos
        var activeDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DiskDriveMetrics d in data.Disks)
        {
            activeDevices.Add(d.Device);
            if (!_diskSections.TryGetValue(d.Device, out (CollapsibleSection Section, TemperatureGraphItem TempGraph) diskEntry))
            {
                var secDisk = new CollapsibleSection();
                secDisk.Configure(d.Label, "#f59e0b", hasSparkline: false, startExpanded: false, collapsible: true);
                var tempGraph = new TemperatureGraphItem($"Temperatura · {d.Label}");
                secDisk.AddBodyElement(tempGraph);
                diskEntry = (secDisk, tempGraph);
                _diskSections[d.Device] = diskEntry;
                DisksPanel.Children.Add(secDisk);
            }
            else
            {
                diskEntry.Section.SetBadgeText(d.Label);
                diskEntry.Section.Visibility = Visibility.Visible;
            }

            string? tempStr = d.Temp is not null ? $"{(int)Math.Round(d.Temp.Value)}°C" : null;
            Brush? tempBrush = d.Temp is not null ? Formatters.GetTempBrush(d.Temp.Value) : null;
            diskEntry.Section.SetData(
                mainText: $"L {d.ReadSpeed} , G {d.WriteSpeed}",
                percentText: $"{d.UsedPercent}%",
                valForBar: d.UsedPercent,
                tempText: tempStr,
                tempBrush: tempBrush);

            if (d.Temp is not null)
            {
                diskEntry.TempGraph.UpdateTemperature(d.Temp.Value, $"Temperatura · {d.Label}");
            }
            else
            {
                diskEntry.TempGraph.SetUnavailable("Temperatura indisponível para esta unidade.");
            }
        }

        foreach ((string dev, (CollapsibleSection Section, TemperatureGraphItem _)) in _diskSections)
        {
            if (!activeDevices.Contains(dev))
            {
                Section.Visibility = Visibility.Collapsed;
            }
        }

        // Disco I/O agregado
        DiskIoMetrics diskIo = data.DiskIo;
        _diskPeakBps = Math.Max(1048576.0, Math.Max(diskIo.TotalBps, _diskPeakBps * 0.92));
        double diskBarPct = Math.Min(100.0, (diskIo.TotalBps / _diskPeakBps) * 100.0);
        SecDiskProcs.SetData(
            mainText: $"L {diskIo.ReadSpeed} , G {diskIo.WriteSpeed}",
            percentText: string.Empty,
            valForBar: diskBarPct);
        _diskProcessList.UpdateProcesses(data.TopDiskProcesses);

        // 5. Rede
        NetworkMetrics net = data.Network;
        double totalNetBps = net.DownBps + net.UpBps;
        _netPeakBps = Math.Max(65536.0, Math.Max(totalNetBps, _netPeakBps * 0.92));
        double netBarPct = Math.Min(100.0, (totalNetBps / _netPeakBps) * 100.0);
        SecNet.SetData(
            mainText: $"↓ {net.DownSpeed}  ↑ {net.UpSpeed}",
            percentText: string.Empty,
            valForBar: netBarPct);
        _netProcessList.UpdateProcesses(data.TopNetProcesses);

        // 6. Temperaturas
        IReadOnlyList<SummaryTempItem> summary = data.SummaryTemps;
        string summaryStr;
        int maxTemp;
        string maxTempStr;
        Brush? maxTempBrush;

        if (summary.Count > 0)
        {
            summaryStr = string.Join(' ', summary.Select(s => $"{s.Label} {s.Value}°"));
            maxTemp = summary.Max(s => s.Value);
            maxTempStr = $"{maxTemp}°C";
            maxTempBrush = Formatters.GetTempBrush(maxTemp);
        }
        else
        {
            summaryStr = "Sensores aguardando LHM";
            maxTemp = 0;
            maxTempStr = "--";
            maxTempBrush = null;
        }

        SecTemp.SetData(
            mainText: summaryStr,
            percentText: string.Empty,
            valForBar: maxTemp,
            tempText: maxTempStr,
            tempBrush: maxTempBrush);

        _detailedTemps.UpdateTemperatures(
            data.AllTemperatures,
            data.LhmConnected,
            hasCpuTemp: cpu.Temp is not null);

        // 7. Rodapé
        FooterMetrics footer = data.Footer;
        LblFooter.Text = $"{footer.TotalProcesses} processos · ligado há {footer.Uptime} · {footer.LhmStatus}";
    }

    private async void HandleKillProcess(int pid, string _name)
    {
        try
        {
            (bool success, string message) = await Task.Run(() => _collector.KillProcess(pid));
            if (!_isClosing)
            {
                ShowActionFeedback(message, success);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WARNING [MainWindow] Falha inesperada ao finalizar PID {pid}: {ex.Message}");
            if (!_isClosing)
            {
                ShowActionFeedback($"Falha ao finalizar PID {pid}: {ex.Message}", success: false);
            }
        }
    }

    private void ShowActionFeedback(string message, bool success)
    {
        string prefix = success ? "✓" : "✕";
        LblActionStatus.Text = $"{prefix} {message}";
        LblActionStatus.Foreground = success ? SuccessStatusBrush : ErrorStatusBrush;
        LblActionStatus.FontWeight = FontWeights.Bold;
        _statusResetTimer.Stop();
        _statusResetTimer.Start();
    }

    private void ResetActionStatus()
    {
        LblActionStatus.Text = DefaultActionStatus;
        LblActionStatus.Foreground = DefaultStatusBrush;
        LblActionStatus.FontWeight = FontWeights.Normal;
    }

    private void UpdatePinButtonVisual()
    {
        if (_isPinned)
        {
            BtnPin.Background = PinActiveBg;
            BtnPin.Foreground = PinActiveFg;
            BtnPin.BorderBrush = PinActiveBorder;
            BtnPin.BorderThickness = new Thickness(1);
        }
        else
        {
            BtnPin.Background = Brushes.Transparent;
            BtnPin.Foreground = PinInactiveFg;
            BtnPin.BorderBrush = Brushes.Transparent;
            BtnPin.BorderThickness = new Thickness(0);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void TitleBar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("DarkContextMenu")
        };

        var autostartItem = new MenuItem
        {
            Header = "Iniciar com o Windows",
            IsCheckable = true,
            IsChecked = ConfigService.IsAutostartEnabled(),
            Style = (Style)Application.Current.FindResource("DarkMenuItemAccent")
        };
        autostartItem.Click += (_, _) =>
        {
            bool enabled = autostartItem.IsChecked;
            bool ok = ConfigService.SetAutostartWindows(enabled);
            if (ok)
            {
                _config.StartWithWindows = enabled;
                ShowActionFeedback(
                    enabled ? "Inicialização com o Windows ativada." : "Inicialização com o Windows desativada.",
                    success: true);
            }
            else
            {
                ShowActionFeedback("Falha ao atualizar inicialização no Registro.", success: false);
            }
        };

        menu.Items.Add(autostartItem);
        menu.PlacementTarget = TitleBarBorder;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void BtnSpecs_Click(object sender, RoutedEventArgs e)
    {
        if (_specsWindow is not null)
        {
            if (_specsWindow.WindowState == WindowState.Minimized)
            {
                _specsWindow.WindowState = WindowState.Normal;
            }
            _specsWindow.Activate();
            return;
        }

        _specsWindow = new HardwareSpecsWindow(_cachedSpecs, report => _cachedSpecs = report)
        {
            Owner = this,
            Topmost = _isPinned,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        _specsWindow.Closed += (_, _) => _specsWindow = null;
        _specsWindow.Show();
    }

    private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnPin_Click(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        _config.IsPinned = _isPinned;
        Topmost = _isPinned;
        if (_specsWindow is not null)
        {
            _specsWindow.Topmost = _isPinned;
        }
        UpdatePinButtonVisual();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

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

    protected override void OnClosing(CancelEventArgs e)
    {
        _isClosing = true;
        Rect bounds = WindowState != WindowState.Normal && RestoreBounds != Rect.Empty
            ? RestoreBounds
            : new Rect(Left, Top, Width, Height);

        _config.X = bounds.Left;
        _config.Y = bounds.Top;
        _config.Width = bounds.Width;
        _config.Height = bounds.Height;
        _config.IsPinned = _isPinned;
        ConfigService.SaveConfig(_config);

        _specsWindow?.Close();
        _statusResetTimer.Stop();
        _cts.Cancel();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts.Dispose();
        base.OnClosed(e);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
