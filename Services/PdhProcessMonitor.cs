using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PCMonitorWidget.Interop;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Services;

public sealed record PdhSampleResult(
    IReadOnlyList<ProcessMetricItem> TopGpu,
    IReadOnlyList<ProcessMetricItem> TopDisk,
    IReadOnlyDictionary<string, (double ReadBps, double WriteBps)> PerDiskSpeeds,
    double TotalDiskReadBps,
    double TotalDiskWriteBps,
    double? CpuPerfPercent);

/// <summary>
/// Monitora GPU, VRAM, Disco I/O por PID, taxas por PhysicalDrive e clock efetivo via uma única query PDH nativa.
/// </summary>
public sealed partial class PdhProcessMonitor : IDisposable
{
    [GeneratedRegex(@"pid_(\d+)_", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PidRegex();

    [GeneratedRegex(@"^(\d+)\s+", RegexOptions.Compiled)]
    private static partial Regex DiskIndexRegex();

    private readonly object _syncLock = new();

    private IntPtr _query;
    private IntPtr _gpuUtilCounter;
    private IntPtr _gpuMemCounter;
    private IntPtr _diskReadCounter;
    private IntPtr _diskWriteCounter;
    private IntPtr _diskPidCounter;
    private IntPtr _physDiskReadCounter;
    private IntPtr _physDiskWriteCounter;
    private IntPtr _cpuPerfCounter;

    private bool _gpuEnabled;
    private bool _procDiskEnabled;
    private bool _physDiskEnabled;
    private bool _cpuPerfEnabled;
    private bool _disposed;

    public PdhProcessMonitor()
    {
        try
        {
            if (NativeMethods.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
            {
                CloseQuery();
                return;
            }

            if (NativeMethods.PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuUtilCounter) == 0 &&
                NativeMethods.PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuMemCounter) == 0)
            {
                _gpuEnabled = true;
            }

            if (NativeMethods.PdhAddEnglishCounterW(_query, @"\Process(*)\IO Read Bytes/sec", IntPtr.Zero, out _diskReadCounter) == 0 &&
                NativeMethods.PdhAddEnglishCounterW(_query, @"\Process(*)\IO Write Bytes/sec", IntPtr.Zero, out _diskWriteCounter) == 0 &&
                NativeMethods.PdhAddEnglishCounterW(_query, @"\Process(*)\ID Process", IntPtr.Zero, out _diskPidCounter) == 0)
            {
                _procDiskEnabled = true;
            }

            if (NativeMethods.PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\Disk Read Bytes/sec", IntPtr.Zero, out _physDiskReadCounter) == 0 &&
                NativeMethods.PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\Disk Write Bytes/sec", IntPtr.Zero, out _physDiskWriteCounter) == 0)
            {
                _physDiskEnabled = true;
            }

            if (NativeMethods.PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _cpuPerfCounter) == 0)
            {
                _cpuPerfEnabled = true;
            }

            if (_gpuEnabled || _procDiskEnabled || _physDiskEnabled || _cpuPerfEnabled)
            {
                NativeMethods.PdhCollectQueryData(_query);
            }
            else
            {
                CloseQuery();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"WARNING [PdhProcessMonitor] PDH indisponível: {ex.Message}");
            CloseQuery();
        }
    }

    public PdhSampleResult Sample(IReadOnlyDictionary<int, string> pidNames, int count = 5)
    {
        lock (_syncLock)
        {
            var emptySpeeds = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
            if (_disposed || _query == IntPtr.Zero || (!_gpuEnabled && !_procDiskEnabled && !_physDiskEnabled && !_cpuPerfEnabled))
            {
                return new PdhSampleResult(Array.Empty<ProcessMetricItem>(), Array.Empty<ProcessMetricItem>(), emptySpeeds, 0.0, 0.0, null);
            }

            if (NativeMethods.PdhCollectQueryData(_query) != 0)
            {
                return new PdhSampleResult(Array.Empty<ProcessMetricItem>(), Array.Empty<ProcessMetricItem>(), emptySpeeds, 0.0, 0.0, null);
            }

            List<ProcessMetricItem> gpuRows = new();
            if (_gpuEnabled)
            {
                Dictionary<int, double> utils = ReadGpuPidArray(_gpuUtilCounter);
                Dictionary<int, double> mems = ReadGpuPidArray(_gpuMemCounter);
                HashSet<int> allPids = new(utils.Keys);
                allPids.UnionWith(mems.Keys);

                foreach (int pid in allPids)
                {
                    if (pid <= 0)
                    {
                        continue;
                    }

                    double util = Math.Min(100.0, utils.GetValueOrDefault(pid, 0.0));
                    double vram = mems.GetValueOrDefault(pid, 0.0);
                    if (util < 0.05 && vram <= 0.0)
                    {
                        continue;
                    }

                    string name = ResolveName(pid, pidNames);
                    string valueText = vram > 0.0
                        ? string.Create(CultureInfo.InvariantCulture, $"{util:F1}% · {Formatters.FormatBytesSize(vram)}")
                        : string.Create(CultureInfo.InvariantCulture, $"{util:F1}%");

                    gpuRows.Add(new ProcessMetricItem(pid, name, valueText, Math.Round(util, 1), vram));
                }

                gpuRows.Sort((a, b) =>
                {
                    int cmp = b.PrimarySort.CompareTo(a.PrimarySort);
                    return cmp != 0 ? cmp : b.SecondarySort.CompareTo(a.SecondarySort);
                });
            }

            List<ProcessMetricItem> diskRows = new();
            if (_procDiskEnabled)
            {
                Dictionary<string, double> reads = ReadInstanceArray(_diskReadCounter);
                Dictionary<string, double> writes = ReadInstanceArray(_diskWriteCounter);
                Dictionary<string, double> pids = ReadInstanceArray(_diskPidCounter);

                foreach ((string inst, double pidDouble) in pids)
                {
                    if (inst is "_Total" or "Idle")
                    {
                        continue;
                    }

                    int pid = (int)pidDouble;
                    if (pid <= 0)
                    {
                        continue;
                    }

                    double rBps = Math.Max(0.0, reads.GetValueOrDefault(inst, 0.0));
                    double wBps = Math.Max(0.0, writes.GetValueOrDefault(inst, 0.0));
                    double totalBps = rBps + wBps;
                    if (totalBps <= 0.0)
                    {
                        continue;
                    }

                    string name = ResolveName(pid, pidNames);
                    string valText = rBps > 0.0 && wBps > 0.0
                        ? $"L {Formatters.FormatBytesSpeed(rBps)} · G {Formatters.FormatBytesSpeed(wBps)}"
                        : rBps > 0.0
                            ? $"L {Formatters.FormatBytesSpeed(rBps)}"
                            : $"G {Formatters.FormatBytesSpeed(wBps)}";

                    diskRows.Add(new ProcessMetricItem(pid, name, valText, totalBps));
                }

                diskRows.Sort((a, b) => b.PrimarySort.CompareTo(a.PrimarySort));
            }

            Dictionary<string, (double ReadBps, double WriteBps)> perDiskSpeeds = new(StringComparer.OrdinalIgnoreCase);
            double totalDiskRead = 0.0;
            double totalDiskWrite = 0.0;
            if (_physDiskEnabled)
            {
                Dictionary<string, double> physReads = ReadInstanceArray(_physDiskReadCounter);
                Dictionary<string, double> physWrites = ReadInstanceArray(_physDiskWriteCounter);

                if (physReads.TryGetValue("_Total", out double tr))
                {
                    totalDiskRead = Math.Max(0.0, tr);
                }
                if (physWrites.TryGetValue("_Total", out double tw))
                {
                    totalDiskWrite = Math.Max(0.0, tw);
                }

                foreach ((string inst, double rVal) in physReads)
                {
                    if (inst == "_Total")
                    {
                        continue;
                    }

                    Match m = DiskIndexRegex().Match(inst);
                    if (!m.Success)
                    {
                        continue;
                    }

                    string physName = $"PhysicalDrive{m.Groups[1].Value}";
                    double wVal = physWrites.GetValueOrDefault(inst, 0.0);
                    perDiskSpeeds[physName] = (Math.Max(0.0, rVal), Math.Max(0.0, wVal));
                }
            }

            double? cpuPerfPercent = null;
            if (_cpuPerfEnabled)
            {
                List<(string Name, double Value)> perfItems = ReadRawItems(_cpuPerfCounter);
                if (perfItems.Count > 0)
                {
                    cpuPerfPercent = perfItems[0].Value;
                }
            }

            return new PdhSampleResult(
                gpuRows.Count > count ? gpuRows.GetRange(0, count) : gpuRows,
                diskRows.Count > count ? diskRows.GetRange(0, count) : diskRows,
                perDiskSpeeds,
                totalDiskRead,
                totalDiskWrite,
                cpuPerfPercent);
        }
    }

    private static List<(string Name, double Value)> ReadRawItems(IntPtr counterHandle)
    {
        if (counterHandle == IntPtr.Zero)
        {
            return new List<(string, double)>();
        }

        uint bufSize = 0;
        uint itemCount = 0;
        uint status = NativeMethods.PdhGetFormattedCounterArrayW(
            counterHandle, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, IntPtr.Zero);

        if ((status != 0 && status != NativeMethods.PDH_MORE_DATA) || itemCount == 0 || bufSize == 0)
        {
            return new List<(string, double)>();
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            status = NativeMethods.PdhGetFormattedCounterArrayW(
                counterHandle, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, buffer);
            if (status != 0)
            {
                return new List<(string, double)>();
            }

            int itemSize = Marshal.SizeOf<NativeMethods.PdhFmtCounterValueItemW>();
            var result = new List<(string, double)>((int)itemCount);
            for (int i = 0; i < itemCount; i++)
            {
                IntPtr itemPtr = IntPtr.Add(buffer, i * itemSize);
                var entry = Marshal.PtrToStructure<NativeMethods.PdhFmtCounterValueItemW>(itemPtr);
                if (entry.FmtValue.CStatus != 0 || entry.SzName == IntPtr.Zero)
                {
                    continue;
                }

                string? name = Marshal.PtrToStringUni(entry.SzName);
                if (!string.IsNullOrEmpty(name))
                {
                    result.Add((name, entry.FmtValue.Union.DoubleValue));
                }
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static Dictionary<int, double> ReadGpuPidArray(IntPtr counterHandle)
    {
        var totals = new Dictionary<int, double>();
        foreach ((string szName, double val) in ReadRawItems(counterHandle))
        {
            if (val <= 0.0)
            {
                continue;
            }

            Match match = PidRegex().Match(szName);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pid) && pid > 0)
            {
                totals[pid] = totals.GetValueOrDefault(pid, 0.0) + val;
            }
        }

        return totals;
    }

    private static Dictionary<string, double> ReadInstanceArray(IntPtr counterHandle)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((string szName, double val) in ReadRawItems(counterHandle))
        {
            map[szName] = val;
        }

        return map;
    }

    private static string ResolveName(int pid, IReadOnlyDictionary<int, string> pidNames)
    {
        if (pidNames.TryGetValue(pid, out string? cached) && !string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        try
        {
            using Process proc = Process.GetProcessById(pid);
            return $"{proc.ProcessName}.exe";
        }
        catch (Exception)
        {
            return $"PID {pid}";
        }
    }

    private void CloseQuery()
    {
        _gpuEnabled = false;
        _procDiskEnabled = false;
        _physDiskEnabled = false;
        _cpuPerfEnabled = false;
        if (_query != IntPtr.Zero)
        {
            NativeMethods.PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }

        _gpuUtilCounter = IntPtr.Zero;
        _gpuMemCounter = IntPtr.Zero;
        _diskReadCounter = IntPtr.Zero;
        _diskWriteCounter = IntPtr.Zero;
        _diskPidCounter = IntPtr.Zero;
        _physDiskReadCounter = IntPtr.Zero;
        _physDiskWriteCounter = IntPtr.Zero;
        _cpuPerfCounter = IntPtr.Zero;
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseQuery();
        }
    }
}
