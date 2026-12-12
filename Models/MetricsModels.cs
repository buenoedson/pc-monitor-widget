namespace PCMonitorWidget.Models;

public sealed record ProcessMetricItem(
    int Pid,
    string Name,
    string ValueText,
    double PrimarySort,
    double SecondarySort = 0.0);

public sealed record CpuMetrics(
    string Name,
    double ClockGhz,
    int Cores,
    int Threads,
    int Percent,
    IReadOnlyList<double> PerCore,
    double? Temp,
    string? TempSource);

public sealed record GpuMetrics(
    string Name,
    double VramTotalGb,
    double VramUsedGb,
    double GpuPercent,
    double GpuTemp);

public sealed record RamMetrics(
    double UsedGb,
    double TotalGb,
    int Percent);

public sealed record DiskIoMetrics(
    string ReadSpeed,
    string WriteSpeed,
    double TotalBps);

public sealed record DiskDriveMetrics(
    string Device,
    string Mountpoint,
    string Label,
    int UsedPercent,
    double? Temp,
    string ReadSpeed,
    string WriteSpeed);

public sealed record NetworkMetrics(
    string DownSpeed,
    string UpSpeed,
    double DownBps,
    double UpBps);

public sealed record TemperatureSensor(
    string Category,
    string Name,
    string Path,
    double Value);

public sealed record SummaryTempItem(
    string Label,
    int Value);

public sealed record FooterMetrics(
    int TotalProcesses,
    string Uptime,
    string LhmStatus);

public sealed record MetricsSnapshot(
    CpuMetrics Cpu,
    IReadOnlyList<ProcessMetricItem> TopCpuProcesses,
    IReadOnlyList<ProcessMetricItem> TopGpuProcesses,
    IReadOnlyList<ProcessMetricItem> TopRamProcesses,
    IReadOnlyList<ProcessMetricItem> TopDiskProcesses,
    IReadOnlyList<ProcessMetricItem> TopNetProcesses,
    GpuMetrics Gpu,
    RamMetrics Ram,
    DiskIoMetrics DiskIo,
    IReadOnlyList<DiskDriveMetrics> Disks,
    NetworkMetrics Network,
    bool LhmConnected,
    IReadOnlyList<SummaryTempItem> SummaryTemps,
    IReadOnlyList<TemperatureSensor> AllTemperatures,
    FooterMetrics Footer);
