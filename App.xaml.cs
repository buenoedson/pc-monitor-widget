using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCMonitorWidget.Interop;
using PCMonitorWidget.Models;
using PCMonitorWidget.Services;

namespace PCMonitorWidget;

public partial class App : Application
{
    private MetricsCollector? _collector;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            int lhmPort = ReadEnvInt("LHM_PORT", defaultVal: 8085, min: 1, max: 65535);
            int pollIntervalMs = ReadEnvInt("POLL_INTERVAL_MS", defaultVal: 1000, min: 250, max: 60000);

            AppConfig config = ConfigService.LoadConfig();
            _collector = new MetricsCollector(lhmPort);

            var window = new MainWindow(_collector, pollIntervalMs, config);
            PositionWindow(window, config);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"CRITICAL [App] Erro fatal ao iniciar PC Monitor Widget: {ex}");
            Shutdown(1);
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Console.Error.WriteLine($"CRITICAL [App] Exceção não tratada na UI: {args.Exception}");
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        Console.Error.WriteLine($"CRITICAL [App] Exceção fatal de domínio: {args.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        Console.Error.WriteLine($"WARNING [App] Exceção não observada em Task: {args.Exception}");
        args.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _collector?.Dispose();
        base.OnExit(e);
    }

    private static void PositionWindow(Window window, AppConfig config)
    {
        double savedX = config.X;
        double savedY = config.Y;
        bool hasSavedPosition = double.IsFinite(savedX) && double.IsFinite(savedY) && !(savedX == -1 && savedY == -1);

        if (hasSavedPosition)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(window);
            int physX = (int)Math.Round((savedX + 20.0) * dpi.DpiScaleX);
            int physY = (int)Math.Round((savedY + 20.0) * dpi.DpiScaleY);
            if (IsPointOnAnyMonitor(physX, physY))
            {
                window.Left = savedX;
                window.Top = savedY;
                return;
            }
        }

        Rect workArea = SystemParameters.WorkArea;
        window.Left = workArea.Right - window.Width - 20;
        window.Top = workArea.Top + 40;
    }

    private static bool IsPointOnAnyMonitor(int x, int y)
    {
        var pt = new NativeMethods.PointNative { X = x, Y = y };
        IntPtr hMonitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONULL);
        if (hMonitor == IntPtr.Zero)
        {
            return false;
        }

        var mi = new NativeMethods.MonitorInfo { cbSize = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        return NativeMethods.GetMonitorInfoW(hMonitor, ref mi);
    }

    private static int ReadEnvInt(string name, int defaultVal, int min, int max)
    {
        string? raw = Environment.GetEnvironmentVariable(name)?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return defaultVal;
        }

        if (int.TryParse(raw, out int val))
        {
            return Math.Clamp(val, min, max);
        }

        Console.Error.WriteLine($"WARNING [App] Valor inválido para {name}='{raw}'; usando padrão {defaultVal}.");
        return defaultVal;
    }
}
