using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCMonitorWidget.Interop;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Services;

/// <summary>
/// Coletor com estado persistente para diferenciais de I/O, temperaturas nativas e métricas por processo.
/// </summary>
public sealed partial class MetricsCollector : IDisposable
{
    [GeneratedRegex(@"^cpu\d*\s+temperature$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CpuCoreTempRegex();

    [GeneratedRegex(@"\b\d+-Core Processor\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CoreCountSuffixRegex();

    private readonly int _lhmPort;
    private readonly HttpClient _httpClient;
    private readonly PdhProcessMonitor _pdhMonitor;
    private readonly bool _hasNvidiaSmi;

    private DateTime _lastSampleTime;
    private DateTime _lastProcSampleTime;
    private DateTime _lastNetProcTime;
    private DateTime _lastLhmFailTime = DateTime.MinValue;

    private long _lastNetRecvBytes;
    private long _lastNetSentBytes;

    private (long Idle, long Total)[] _lastCoreCpuTimes = Array.Empty<(long, long)>();
    private Dictionary<int, double> _procCpuTimesCache = new();
    private Dictionary<int, ulong> _netIoCache = new();
    private Dictionary<string, DiskMeta>? _diskMeta;
    private bool _disposed;

    public int LhmPort => _lhmPort;
    public string CpuName { get; }
    public int PhysicalCores { get; }
    public int LogicalThreads { get; }

    private sealed record DiskMeta(string PhysicalDrive, string MediaType);

    public MetricsCollector(int lhmPort = 8085)
    {
        _lhmPort = lhmPort;
        CpuName = GetCpuBrandName();
        LogicalThreads = Math.Max(1, Environment.ProcessorCount);
        PhysicalCores = GetPhysicalCoreCount(LogicalThreads);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(350)
        };
        _pdhMonitor = new PdhProcessMonitor();
        _hasNvidiaSmi = DetectNvidiaSmi();

        DateTime now = DateTime.UtcNow;
        _lastSampleTime = now;
        _lastProcSampleTime = now;
        _lastNetProcTime = now;

        (_lastNetRecvBytes, _lastNetSentBytes) = ReadTotalNetworkBytes();
        _lastCoreCpuTimes = ReadSystemProcessorPerformanceTimes();
    }

    private static string GetCpuBrandName()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            string? raw = key?.GetValue("ProcessorNameString")?.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string name = CoreCountSuffixRegex().Replace(raw.Trim(), string.Empty);
                return string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Console.Error.WriteLine($"WARNING [MetricsCollector] Falha ao ler nome da CPU no registro: {ex.Message}");
        }

        return "Processador Windows";
    }

    private static int GetPhysicalCoreCount(int fallbackLogical)
    {
        try
        {
            uint len = 0;
            NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0)
            {
                return Math.Max(1, fallbackLogical / 2);
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, buffer, ref len))
                {
                    return Math.Max(1, fallbackLogical / 2);
                }

                int count = 0;
                int offset = 0;
                while (offset < len)
                {
                    // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship (4 bytes) + Size (4 bytes)
                    int size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0)
                    {
                        break;
                    }

                    count++;
                    offset += size;
                }

                return count > 0 ? count : Math.Max(1, fallbackLogical / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception)
        {
            return Math.Max(1, fallbackLogical / 2);
        }
    }

    private static bool DetectNvidiaSmi()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "nvidia-smi.exe");
                    if (File.Exists(candidate))
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                    // Ignora caminhos inválidos no PATH
                }
            }
        }

        string sysCandidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
        return File.Exists(sysCandidate);
    }

    private static (long Idle, long Total)[] ReadSystemProcessorPerformanceTimes()
    {
        int structSize = Marshal.SizeOf<NativeMethods.SystemProcessorPerformanceInformation>();
        int count = Math.Max(1, Environment.ProcessorCount);
        uint bufSize = (uint)(structSize * count);
        IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            int status = NativeMethods.NtQuerySystemInformation(
                NativeMethods.SystemProcessorPerformanceInformationClass, buffer, bufSize, out uint retLen);
            if (status != 0 || retLen == 0)
            {
                return Array.Empty<(long, long)>();
            }

            int actualCount = (int)(retLen / structSize);
            var result = new (long Idle, long Total)[actualCount];
            for (int i = 0; i < actualCount; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.SystemProcessorPerformanceInformation>(
                    IntPtr.Add(buffer, i * structSize));
                long total = info.KernelTime + info.UserTime;
                result[i] = (info.IdleTime, total);
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private (int OverallPercent, List<double> PerCorePercent) ComputeCpuUsage()
    {
        (long Idle, long Total)[] current = ReadSystemProcessorPerformanceTimes();
        if (current.Length == 0 || _lastCoreCpuTimes.Length != current.Length)
        {
            _lastCoreCpuTimes = current;
            return (0, Enumerable.Repeat(0.0, LogicalThreads).ToList());
        }

        var perCore = new List<double>(current.Length);
        double sum = 0.0;
        for (int i = 0; i < current.Length; i++)
        {
            long deltaTotal = current[i].Total - _lastCoreCpuTimes[i].Total;
            long deltaIdle = current[i].Idle - _lastCoreCpuTimes[i].Idle;
            double pct = deltaTotal > 0
                ? Math.Clamp((double)(deltaTotal - deltaIdle) / deltaTotal * 100.0, 0.0, 100.0)
                : 0.0;
            perCore.Add(Math.Round(pct, 1));
            sum += pct;
        }

        _lastCoreCpuTimes = current;
        int overall = (int)Math.Round(sum / current.Length);
        return (Math.Clamp(overall, 0, 100), perCore);
    }

    private static double GetCpuClockGhz(double? pdhCpuPerfPercent)
    {
        int structSize = Marshal.SizeOf<NativeMethods.ProcessorPowerInformation>();
        int count = Math.Max(1, Environment.ProcessorCount);
        uint bufSize = (uint)(structSize * count);
        IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            uint status = NativeMethods.CallNtPowerInformation(
                NativeMethods.ProcessorInformation, IntPtr.Zero, 0, buffer, bufSize);
            if (status != 0)
            {
                return 0.0;
            }

            var first = Marshal.PtrToStructure<NativeMethods.ProcessorPowerInformation>(buffer);
            double baseMhz = first.MaxMhz > 0 ? first.MaxMhz : first.CurrentMhz;
            double mhz = pdhCpuPerfPercent is > 0.0 && first.MaxMhz > 0
                ? baseMhz * (pdhCpuPerfPercent.Value / 100.0)
                : (first.CurrentMhz > 0 ? first.CurrentMhz : baseMhz);

            return Math.Round(mhz / 1000.0, 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static (long RecvBytes, long SentBytes) ReadTotalNetworkBytes()
    {
        long recv = 0;
        long sent = 0;
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceStatistics stats = ni.GetIPStatistics();
                recv += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
            // Ignora falha transitória de interface de rede
        }

        return (recv, sent);
    }

    private static async Task<Dictionary<string, DiskMeta>> LoadDiskMetadataAsync(CancellationToken ct)
    {
        const string psCmd =
            "Get-Partition | Where-Object DriveLetter | ForEach-Object { " +
            "$n = $_.DiskNumber; " +
            "$pd = Get-PhysicalDisk | Where-Object DeviceId -eq \"$n\" | Select-Object -First 1; " +
            "[PSCustomObject]@{ " +
            "Letter = \"$($_.DriveLetter):\"; " +
            "PhysicalDrive = \"PhysicalDrive$n\"; " +
            "MediaType = if ($pd) { [string]$pd.MediaType } else { \"\" } " +
            "} } | ConvertTo-Json -Compress";

        var mapping = new Dictionary<string, DiskMeta>(StringComparer.OrdinalIgnoreCase);
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(psCmd);

            proc = Process.Start(psi);
            if (proc is null)
            {
                return mapping;
            }

            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(3000);

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = await stdoutTask;

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return mapping;
            }

            using JsonDocument doc = JsonDocument.Parse(stdout.Trim());
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement elem in doc.RootElement.EnumerateArray())
                {
                    AddDiskMetaElement(elem, mapping);
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                AddDiskMetaElement(doc.RootElement, mapping);
            }
        }
        catch (OperationCanceledException)
        {
            if (proc is not null)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* noop */ }
            }

            if (ct.IsCancellationRequested)
            {
                throw;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            // Ignora silenciosamente se PowerShell/Storage falhar
        }
        finally
        {
            proc?.Dispose();
        }

        return mapping;
    }

    private static void AddDiskMetaElement(JsonElement elem, Dictionary<string, DiskMeta> mapping)
    {
        if (elem.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string letter = elem.TryGetProperty("Letter", out JsonElement lProp) ? (lProp.GetString() ?? string.Empty).ToUpperInvariant() : string.Empty;
        if (string.IsNullOrEmpty(letter))
        {
            return;
        }

        string phys = elem.TryGetProperty("PhysicalDrive", out JsonElement pProp) ? (pProp.GetString() ?? string.Empty) : string.Empty;
        string media = elem.TryGetProperty("MediaType", out JsonElement mProp) ? (mProp.GetString() ?? string.Empty) : string.Empty;
        mapping[letter] = new DiskMeta(phys, media);
    }

    private static Dictionary<string, double> QueryDiskTemperaturesIoctl(IEnumerable<string> physicalDrives)
    {
        var temps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (string drive in physicalDrives)
        {
            if (string.IsNullOrWhiteSpace(drive))
            {
                continue;
            }

            string devPath = $@"\\.\{drive}";
            IntPtr handle = NativeMethods.CreateFileW(
                devPath,
                0,
                NativeMethods.FILE_SHARE_READ_WRITE,
                IntPtr.Zero,
                NativeMethods.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle == IntPtr.Zero || handle == NativeMethods.InvalidHandleValue)
            {
                continue;
            }

            try
            {
                byte[] outBuf = new byte[1024];
                foreach (uint propId in new uint[] { 52, 51 })
                {
                    var query = new NativeMethods.StoragePropertyQuery
                    {
                        PropertyId = propId,
                        QueryType = 0,
                        AdditionalParameters = 0
                    };

                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                        ref query,
                        (uint)Marshal.SizeOf<NativeMethods.StoragePropertyQuery>(),
                        outBuf,
                        (uint)outBuf.Length,
                        out uint returned,
                        IntPtr.Zero);

                    if (ok && returned >= 28)
                    {
                        ushort infoCount = BitConverter.ToUInt16(outBuf, 12);
                        if (infoCount > 0)
                        {
                            short tempC = BitConverter.ToInt16(outBuf, 26);
                            if (tempC > -20 && tempC < 120)
                            {
                                temps[drive] = tempC;
                                break;
                            }
                        }
                    }
                }
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        return temps;
    }

    private static (double? CpuTemp, List<TemperatureSensor> Sensors) QueryAfterburnerTemperatures()
    {
        IntPtr handle = NativeMethods.OpenFileMappingW(NativeMethods.FILE_MAP_READ, false, "MAHMSharedMemory");
        if (handle == IntPtr.Zero)
        {
            return (null, new List<TemperatureSensor>());
        }

        var sensors = new List<TemperatureSensor>();
        double? cpuTemp = null;
        var coreTemps = new List<double>();

        try
        {
            IntPtr hdrPtr = NativeMethods.MapViewOfFile(handle, NativeMethods.FILE_MAP_READ, 0, 0, (UIntPtr)32);
            if (hdrPtr == IntPtr.Zero)
            {
                return (null, sensors);
            }

            byte[] hdrRaw = new byte[32];
            try
            {
                Marshal.Copy(hdrPtr, hdrRaw, 0, 32);
            }
            finally
            {
                NativeMethods.UnmapViewOfFile(hdrPtr);
            }

            if (hdrRaw[0] != (byte)'M' || hdrRaw[1] != (byte)'H' || hdrRaw[2] != (byte)'A' || hdrRaw[3] != (byte)'M')
            {
                return (null, sensors);
            }

            uint hdrSz = BitConverter.ToUInt32(hdrRaw, 8);
            uint numEntries = BitConverter.ToUInt32(hdrRaw, 12);
            uint entrySz = BitConverter.ToUInt32(hdrRaw, 16);

            if (entrySz < (5 * 260 + 4) || hdrSz < 32 || hdrSz > 65536 || numEntries == 0 || numEntries > 2048)
            {
                return (null, sensors);
            }

            ulong totalSizeU = (ulong)hdrSz + (ulong)numEntries * entrySz;
            if (totalSizeU > 32UL * 1024 * 1024)
            {
                return (null, sensors);
            }

            int totalSize = (int)totalSizeU;
            IntPtr viewPtr = NativeMethods.MapViewOfFile(handle, NativeMethods.FILE_MAP_READ, 0, 0, (UIntPtr)totalSize);
            if (viewPtr == IntPtr.Zero)
            {
                return (null, sensors);
            }

            byte[] raw = new byte[totalSize];
            try
            {
                Marshal.Copy(viewPtr, raw, 0, totalSize);
            }
            finally
            {
                NativeMethods.UnmapViewOfFile(viewPtr);
            }

            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < numEntries; i++)
            {
                int off = (int)(hdrSz + (uint)i * entrySz);
                string name = ReadNullTerminatedLatin1(raw, off, 260);
                string units = ReadNullTerminatedLatin1(raw, off + 260, 260);
                float val = BitConverter.ToSingle(raw, off + 5 * 260);

                if (!units.Contains("°c", StringComparison.OrdinalIgnoreCase) || val <= 0.0f || val >= 150.0f)
                {
                    continue;
                }

                string lowName = name.ToLowerInvariant();
                if (lowName == "cpu temperature")
                {
                    cpuTemp = val;
                    if (seenNames.Add(name))
                    {
                        sensors.Add(new TemperatureSensor("CPU", "CPU Package", $"Afterburner > {name}", Math.Round(val, 1)));
                    }
                }
                else if (CpuCoreTempRegex().IsMatch(lowName))
                {
                    coreTemps.Add(val);
                }
                else if (lowName.Contains("cpu", StringComparison.Ordinal) && lowName.Contains("temp", StringComparison.Ordinal))
                {
                    if (seenNames.Add(name))
                    {
                        sensors.Add(new TemperatureSensor("CPU", name, $"Afterburner > {name}", Math.Round(val, 1)));
                    }
                }
                else if (lowName.Contains("gpu", StringComparison.Ordinal) && lowName.Contains("temp", StringComparison.Ordinal))
                {
                    if (seenNames.Add(name))
                    {
                        sensors.Add(new TemperatureSensor("GPU", name, $"Afterburner > {name}", Math.Round(val, 1)));
                    }
                }
            }

            if (cpuTemp is null && coreTemps.Count > 0)
            {
                cpuTemp = coreTemps.Average();
                sensors.Insert(0, new TemperatureSensor("CPU", "CPU (Média Núcleos)", "Afterburner > CPU", Math.Round(cpuTemp.Value, 1)));
            }
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }

        return (cpuTemp, sensors);
    }

    private static string ReadNullTerminatedLatin1(byte[] buffer, int offset, int maxLen)
    {
        int len = 0;
        while (len < maxLen && buffer[offset + len] != 0)
        {
            len++;
        }

        return Encoding.Latin1.GetString(buffer, offset, len).Trim();
    }

    private async Task<(bool Connected, Dictionary<string, double> SummaryTemps, List<TemperatureSensor> AllSensors)>
        QueryLibreHardwareMonitorAsync(CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;
        if (_lastLhmFailTime != DateTime.MinValue && (now - _lastLhmFailTime).TotalSeconds < 5.0)
        {
            return (false, new Dictionary<string, double>(), new List<TemperatureSensor>());
        }

        var summaryTemps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var allSensors = new List<TemperatureSensor>();
        string url = $"http://127.0.0.1:{_lhmPort}/data.json";

        try
        {
            using HttpResponseMessage resp = await _httpClient.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                _lastLhmFailTime = DateTime.MinValue;
                string body = await resp.Content.ReadAsStringAsync(ct);
                using JsonDocument doc = JsonDocument.Parse(body);
                ExtractLhmAllTemperatures(doc.RootElement, summaryTemps, allSensors, string.Empty);
                return (true, summaryTemps, allSensors);
            }

            _lastLhmFailTime = now;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _lastLhmFailTime = now;
            if (ex is JsonException)
            {
                Console.Error.WriteLine($"WARNING [MetricsCollector] Resposta JSON inválida do LHM: {ex.Message}");
            }
        }

        return (false, summaryTemps, allSensors);
    }

    private static void ExtractLhmAllTemperatures(
        JsonElement node,
        Dictionary<string, double> summary,
        List<TemperatureSensor> allSensors,
        string parentPath)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string text = node.TryGetProperty("Text", out JsonElement textProp) ? (textProp.GetString() ?? string.Empty).Trim() : string.Empty;
        string currentPath = string.IsNullOrEmpty(parentPath) ? text : $"{parentPath} > {text}";
        string sensorId = node.TryGetProperty("SensorId", out JsonElement idProp) ? (idProp.GetString() ?? string.Empty).ToLowerInvariant() : string.Empty;

        if (sensorId.Contains("/temperature/", StringComparison.Ordinal))
        {
            string valStr = node.TryGetProperty("Value", out JsonElement valProp)
                ? (valProp.GetString() ?? string.Empty).Replace("°C", string.Empty, StringComparison.Ordinal).Replace(',', '.').Trim()
                : string.Empty;

            if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double tempVal))
            {
                string pathLower = currentPath.ToLowerInvariant();
                string category;

                if (pathLower.Contains("cpu", StringComparison.Ordinal) ||
                    pathLower.Contains("core", StringComparison.Ordinal) ||
                    pathLower.Contains("package", StringComparison.Ordinal))
                {
                    category = "CPU";
                    if (pathLower.Contains("package", StringComparison.Ordinal) || !summary.ContainsKey("cpu"))
                    {
                        summary["cpu"] = tempVal;
                    }
                }
                else if (pathLower.Contains("gpu", StringComparison.Ordinal))
                {
                    category = "GPU";
                    if (!summary.ContainsKey("gpu"))
                    {
                        summary["gpu"] = tempVal;
                    }
                }
                else if (pathLower.Contains("hdd", StringComparison.Ordinal) ||
                         pathLower.Contains("nvme", StringComparison.Ordinal) ||
                         pathLower.Contains("ssd", StringComparison.Ordinal) ||
                         pathLower.Contains("drive", StringComparison.Ordinal) ||
                         pathLower.Contains("samsung", StringComparison.Ordinal) ||
                         pathLower.Contains("wdc", StringComparison.Ordinal) ||
                         pathLower.Contains("seagate", StringComparison.Ordinal) ||
                         pathLower.Contains("xpg", StringComparison.Ordinal))
                {
                    category = "Disco";
                    summary[text] = tempVal;
                }
                else
                {
                    category = "Placa-mãe";
                }

                allSensors.Add(new TemperatureSensor(category, text, currentPath, tempVal));
            }
        }

        if (node.TryGetProperty("Children", out JsonElement children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                ExtractLhmAllTemperatures(child, summary, allSensors, currentPath);
            }
        }
    }

    private async Task<GpuMetrics?> QueryGpuNvidiaAsync(CancellationToken ct)
    {
        if (!_hasNvidiaSmi)
        {
            return null;
        }

        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total,memory.used,utilization.gpu,temperature.gpu --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(600);

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = await stdoutTask;

            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                string firstLine = stdout.Trim().Split('\n')[0];
                string[] parts = firstLine.Split(',');
                if (parts.Length >= 5 &&
                    double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double vramTotalMb) &&
                    double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double vramUsedMb) &&
                    double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double gpuUtil) &&
                    double.TryParse(parts[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double gpuTemp))
                {
                    string name = parts[0].Trim()
                        .Replace("NVIDIA GeForce ", string.Empty, StringComparison.Ordinal)
                        .Replace("GeForce ", string.Empty, StringComparison.Ordinal);

                    return new GpuMetrics(
                        name,
                        vramTotalMb / 1024.0,
                        vramUsedMb / 1024.0,
                        gpuUtil,
                        gpuTemp);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (proc is not null)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* noop */ }
            }

            if (ct.IsCancellationRequested)
            {
                throw;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            // Ignora falha transitória do nvidia-smi
        }
        finally
        {
            proc?.Dispose();
        }

        return null;
    }

    private (List<ProcessMetricItem> TopCpu, List<ProcessMetricItem> TopRam, Dictionary<int, string> PidNames, int TotalProcesses)
        CollectCpuAndRamProcesses(int count = 5)
    {
        DateTime now = DateTime.UtcNow;
        double dt = Math.Max(0.1, (now - _lastProcSampleTime).TotalSeconds);
        _lastProcSampleTime = now;

        var currentCache = new Dictionary<int, double>();
        var pidNames = new Dictionary<int, string>();
        var cpuProcs = new List<ProcessMetricItem>();
        var ramProcs = new List<ProcessMetricItem>();

        Process[] allProcs = Process.GetProcesses();
        int totalProcsCount = allProcs.Length;

        foreach (Process p in allProcs)
        {
            try
            {
                int pid = p.Id;
                if (pid <= 0)
                {
                    continue;
                }

                string rawName = string.IsNullOrEmpty(p.ProcessName) ? "process" : p.ProcessName;
                if (rawName.Equals("Idle", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Equals("System Idle Process", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string displayName = rawName.Equals("System", StringComparison.OrdinalIgnoreCase)
                    ? rawName
                    : $"{rawName}.exe";
                pidNames[pid] = displayName;

                try
                {
                    double totalSec = p.TotalProcessorTime.TotalSeconds;
                    currentCache[pid] = totalSec;
                    double pct = 0.0;
                    if (_procCpuTimesCache.TryGetValue(pid, out double prevSec))
                    {
                        double deltaCpu = Math.Max(0.0, totalSec - prevSec);
                        pct = (deltaCpu / (dt * LogicalThreads)) * 100.0;
                    }

                    double roundedPct = Math.Round(pct, 1);
                    string valText = string.Create(CultureInfo.InvariantCulture, $"{roundedPct:F1}%");
                    cpuProcs.Add(new ProcessMetricItem(pid, displayName, valText, roundedPct));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Processos protegidos sem acesso a TotalProcessorTime ainda podem expor WorkingSet64
                }

                long rss = p.WorkingSet64;
                if (rss > 0)
                {
                    ramProcs.Add(new ProcessMetricItem(pid, displayName, Formatters.FormatBytesSize(rss), rss));
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Processo encerrou durante varredura
            }
            finally
            {
                p.Dispose();
            }
        }

        _procCpuTimesCache = currentCache;
        cpuProcs.Sort((a, b) => b.PrimarySort.CompareTo(a.PrimarySort));
        ramProcs.Sort((a, b) => b.PrimarySort.CompareTo(a.PrimarySort));

        return (
            cpuProcs.Count > count ? cpuProcs.GetRange(0, count) : cpuProcs,
            ramProcs.Count > count ? ramProcs.GetRange(0, count) : ramProcs,
            pidNames,
            totalProcsCount);
    }

    private List<ProcessMetricItem> GetTopNetProcesses(IReadOnlyDictionary<int, string> pidNames, int count = 5)
    {
        DateTime now = DateTime.UtcNow;
        double dt = Math.Max(0.1, (now - _lastNetProcTime).TotalSeconds);
        _lastNetProcTime = now;

        var connCounts = new Dictionary<int, int>();
        CountTcpConnections(NativeMethods.AfInet, connCounts);
        CountTcpConnections(NativeMethods.AfInet6, connCounts);
        CountUdpEndpoints(NativeMethods.AfInet, connCounts);
        CountUdpEndpoints(NativeMethods.AfInet6, connCounts);

        var newCache = new Dictionary<int, ulong>();
        var netProcs = new List<ProcessMetricItem>();

        foreach ((int pid, int conns) in connCounts)
        {
            if (pid <= 0)
            {
                continue;
            }

            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, pid);
            if (hProc == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                if (!NativeMethods.GetProcessIoCounters(hProc, out NativeMethods.IoCounters io))
                {
                    continue;
                }

                ulong otherBytes = io.OtherTransferCount;
                newCache[pid] = otherBytes;

                double bps = 0.0;
                if (_netIoCache.TryGetValue(pid, out ulong prevBytes) && otherBytes >= prevBytes)
                {
                    bps = (otherBytes - prevBytes) / dt;
                }

                string name = pidNames.TryGetValue(pid, out string? n) ? n : ResolveProcessNameFallback(pid);
                string valText = $"{Formatters.FormatBytesSpeed(bps)} · {conns} cx";
                netProcs.Add(new ProcessMetricItem(pid, name, valText, bps, conns));
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        _netIoCache = newCache;
        netProcs.Sort((a, b) =>
        {
            int cmp = b.PrimarySort.CompareTo(a.PrimarySort);
            return cmp != 0 ? cmp : b.SecondarySort.CompareTo(a.SecondarySort);
        });

        return netProcs.Count > count ? netProcs.GetRange(0, count) : netProcs;
    }

    private static string ResolveProcessNameFallback(int pid)
    {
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

    private static void CountTcpConnections(int addressFamily, Dictionary<int, int> connCounts)
    {
        uint size = 0;
        NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, NativeMethods.TcpTableOwnerPidAll, 0);
        if (size == 0)
        {
            return;
        }

        size += 4096;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (NativeMethods.GetExtendedTcpTable(buffer, ref size, false, addressFamily, NativeMethods.TcpTableOwnerPidAll, 0) != 0)
            {
                return;
            }

            int numEntries = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = IntPtr.Add(buffer, 4);
            int rowSize = addressFamily == NativeMethods.AfInet
                ? Marshal.SizeOf<NativeMethods.MibTcpRowOwnerPid>()
                : Marshal.SizeOf<NativeMethods.MibTcp6RowOwnerPid>();

            for (int i = 0; i < numEntries; i++)
            {
                if (addressFamily == NativeMethods.AfInet)
                {
                    var row = Marshal.PtrToStructure<NativeMethods.MibTcpRowOwnerPid>(rowPtr);
                    if (row.dwState == NativeMethods.MibTcpStateEstab && row.dwOwningPid > 0)
                    {
                        int pid = (int)row.dwOwningPid;
                        connCounts[pid] = connCounts.GetValueOrDefault(pid, 0) + 1;
                    }
                }
                else
                {
                    var row6 = Marshal.PtrToStructure<NativeMethods.MibTcp6RowOwnerPid>(rowPtr);
                    if (row6.dwState == NativeMethods.MibTcpStateEstab && row6.dwOwningPid > 0)
                    {
                        int pid = (int)row6.dwOwningPid;
                        connCounts[pid] = connCounts.GetValueOrDefault(pid, 0) + 1;
                    }
                }

                rowPtr = IntPtr.Add(rowPtr, rowSize);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void CountUdpEndpoints(int addressFamily, Dictionary<int, int> connCounts)
    {
        uint size = 0;
        NativeMethods.GetExtendedUdpTable(IntPtr.Zero, ref size, false, addressFamily, NativeMethods.UdpTableOwnerPid, 0);
        if (size == 0)
        {
            return;
        }

        size += 4096;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (NativeMethods.GetExtendedUdpTable(buffer, ref size, false, addressFamily, NativeMethods.UdpTableOwnerPid, 0) != 0)
            {
                return;
            }

            int numEntries = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = IntPtr.Add(buffer, 4);
            int rowSize = addressFamily == NativeMethods.AfInet
                ? Marshal.SizeOf<NativeMethods.MibUdpRowOwnerPid>()
                : Marshal.SizeOf<NativeMethods.MibUdp6RowOwnerPid>();

            for (int i = 0; i < numEntries; i++)
            {
                uint rawPid = addressFamily == NativeMethods.AfInet
                    ? Marshal.PtrToStructure<NativeMethods.MibUdpRowOwnerPid>(rowPtr).dwOwningPid
                    : Marshal.PtrToStructure<NativeMethods.MibUdp6RowOwnerPid>(rowPtr).dwOwningPid;

                if (rawPid > 0)
                {
                    int pid = (int)rawPid;
                    connCounts[pid] = connCounts.GetValueOrDefault(pid, 0) + 1;
                }

                rowPtr = IntPtr.Add(rowPtr, rowSize);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public (bool Success, string Message) KillProcess(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            string procName = $"{p.ProcessName}.exe";
            bool closedGracefully = false;

            try
            {
                if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow())
                {
                    closedGracefully = p.WaitForExit(1500);
                }
            }
            catch (InvalidOperationException)
            {
                return (true, $"O processo (PID: {pid}) já foi encerrado.");
            }

            if (!closedGracefully && !p.HasExited)
            {
                p.Kill(entireProcessTree: false);
                p.WaitForExit(1500);
            }

            return (true, $"Processo '{procName}' (PID: {pid}) finalizado com sucesso.");
        }
        catch (ArgumentException)
        {
            return (true, $"O processo (PID: {pid}) já foi encerrado.");
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            return (false,
                $"Acesso negado ao PID {pid}. Para finalizar processos de sistema ou protegidos, execute o widget como Administrador.");
        }
        catch (InvalidOperationException)
        {
            return (true, $"O processo (PID: {pid}) já foi encerrado.");
        }
        catch (Exception ex)
        {
            return (false, $"Falha ao finalizar PID {pid}: {ex.Message}");
        }
    }

    public async Task<MetricsSnapshot> CollectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DateTime now = DateTime.UtcNow;
        double deltaTime = Math.Max(0.1, (now - _lastSampleTime).TotalSeconds);

        _diskMeta ??= await LoadDiskMetadataAsync(ct);

        ct.ThrowIfCancellationRequested();

        // 1. CPU & Top Processos + PDH (coletados em conjunto para aproveitar o clock via PDH)
        (int overallCpu, List<double> perCoreCpu) = ComputeCpuUsage();
        (List<ProcessMetricItem> topCpu, List<ProcessMetricItem> topRam, Dictionary<int, string> pidNames, int totalProcsCount) =
            CollectCpuAndRamProcesses(5);
        PdhSampleResult pdhSample = _pdhMonitor.Sample(pidNames, 5);
        List<ProcessMetricItem> topNet = GetTopNetProcesses(pidNames, 5);

        double currentClockGhz = GetCpuClockGhz(pdhSample.CpuPerfPercent);

        ct.ThrowIfCancellationRequested();

        // 2. Sensores Térmicos (LHM -> MSI Afterburner -> IOCTL Discos)
        (bool lhmOk, Dictionary<string, double> lhmTemps, List<TemperatureSensor> lhmDetailedSensors) =
            await QueryLibreHardwareMonitorAsync(ct);
        (double? mahmCpuTemp, List<TemperatureSensor> mahmSensors) = QueryAfterburnerTemperatures();

        double? cpuTemp = null;
        string? cpuTempSource = null;
        if (lhmTemps.TryGetValue("cpu", out double lhmCpu))
        {
            cpuTemp = lhmCpu;
            cpuTempSource = "LHM";
        }
        else if (mahmCpuTemp is not null)
        {
            cpuTemp = mahmCpuTemp;
            cpuTempSource = "Afterburner";
        }

        ct.ThrowIfCancellationRequested();

        // 3. GPU
        GpuMetrics? gpuData = await QueryGpuNvidiaAsync(ct);
        if (gpuData is null)
        {
            double? fallbackTemp = lhmTemps.TryGetValue("gpu", out double lhmGpu) ? lhmGpu : null;
            if (fallbackTemp is null)
            {
                TemperatureSensor? mahmGpu = mahmSensors.FirstOrDefault(s => s.Category == "GPU");
                if (mahmGpu is not null)
                {
                    fallbackTemp = mahmGpu.Value;
                }
            }

            gpuData = new GpuMetrics("GPU", 0.0, 0.0, 0.0, fallbackTemp ?? 0.0);
        }
        else if (lhmTemps.TryGetValue("gpu", out double lhmGpuTemp))
        {
            gpuData = gpuData with { GpuTemp = lhmGpuTemp };
        }

        // 4. RAM
        var memStatus = new NativeMethods.MemoryStatusEx
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
        };
        double ramUsedGb = 0.0;
        double ramTotalGb = 0.0;
        int ramPercent = 0;
        if (NativeMethods.GlobalMemoryStatusEx(ref memStatus))
        {
            ulong usedBytes = memStatus.ullTotalPhys - memStatus.ullAvailPhys;
            ramUsedGb = Math.Round(usedBytes / (1024.0 * 1024.0 * 1024.0), 1);
            ramTotalGb = Math.Round(memStatus.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 1);
            ramPercent = (int)memStatus.dwMemoryLoad;
        }

        // 5. I/O Rede
        (long curRecv, long curSent) = ReadTotalNetworkBytes();
        double netRecvSpeed = Math.Max(0.0, (curRecv - _lastNetRecvBytes) / deltaTime);
        double netSentSpeed = Math.Max(0.0, (curSent - _lastNetSentBytes) / deltaTime);
        _lastNetRecvBytes = curRecv;
        _lastNetSentBytes = curSent;

        // 6. Discos (I/O global, por unidade física e temperaturas IOCTL)
        double diskReadSpeed = pdhSample.TotalDiskReadBps;
        double diskWriteSpeed = pdhSample.TotalDiskWriteBps;

        HashSet<string> uniquePhysDrives = new(StringComparer.OrdinalIgnoreCase);
        foreach (DiskMeta meta in _diskMeta.Values)
        {
            if (!string.IsNullOrEmpty(meta.PhysicalDrive))
            {
                uniquePhysDrives.Add(meta.PhysicalDrive);
            }
        }

        Dictionary<string, double> ioctlDiskTemps = QueryDiskTemperaturesIoctl(uniquePhysDrives);
        var disksInfo = new List<DiskDriveMetrics>();

        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is DriveType.CDRom or DriveType.NoRootDirectory || !drive.IsReady)
                {
                    continue;
                }

                try
                {
                    long totalSize = drive.TotalSize;
                    if (totalSize <= 0)
                    {
                        continue;
                    }

                    long freeSpace = drive.TotalFreeSpace;
                    int usedPercent = (int)Math.Clamp(((double)(totalSize - freeSpace) / totalSize) * 100.0, 0.0, 100.0);

                    string driveLetter = drive.Name.TrimEnd('\\').ToUpperInvariant();
                    _diskMeta.TryGetValue(driveLetter, out DiskMeta? meta);
                    string mediaType = (meta?.MediaType ?? string.Empty).ToUpperInvariant();
                    string prefix = mediaType.Contains("SSD", StringComparison.Ordinal)
                        ? "SSD"
                        : mediaType.Contains("HDD", StringComparison.Ordinal)
                            ? "HD"
                            : "DISK";

                    string physDrive = meta?.PhysicalDrive ?? string.Empty;
                    (double dRead, double dWrite) = !string.IsNullOrEmpty(physDrive) &&
                        pdhSample.PerDiskSpeeds.TryGetValue(physDrive, out (double ReadBps, double WriteBps) perDisk)
                            ? perDisk
                            : (diskReadSpeed, diskWriteSpeed);

                    double? driveTemp = null;
                    string mountUpper = drive.Name.ToUpperInvariant();
                    foreach ((string tName, double tVal) in lhmTemps)
                    {
                        string tUpper = tName.ToUpperInvariant();
                        if (tUpper.Contains(driveLetter, StringComparison.Ordinal) || tUpper.Contains(mountUpper, StringComparison.Ordinal))
                        {
                            driveTemp = tVal;
                            break;
                        }
                    }

                    if (driveTemp is null && !string.IsNullOrEmpty(physDrive) &&
                        ioctlDiskTemps.TryGetValue(physDrive, out double ioctlTemp))
                    {
                        driveTemp = ioctlTemp;
                    }

                    disksInfo.Add(new DiskDriveMetrics(
                        drive.Name,
                        drive.Name,
                        $"{prefix} {driveLetter}",
                        usedPercent,
                        driveTemp,
                        Formatters.FormatBytesSpeed(dRead),
                        Formatters.FormatBytesSpeed(dWrite)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ignora unidade inacessível
                }
            }
        }
        catch (IOException)
        {
            // Ignora erro ao listar unidades
        }

        // Lista consolidada de sensores térmicos
        var allTemperatures = new List<TemperatureSensor>();
        if (lhmOk && lhmDetailedSensors.Count > 0)
        {
            allTemperatures.AddRange(lhmDetailedSensors);
            string lhmDiskNames = string.Join(' ',
                lhmDetailedSensors.Where(s => s.Category == "Disco").Select(s => s.Name.ToUpperInvariant()));

            foreach (DiskDriveMetrics d in disksInfo)
            {
                string shortLetter = d.Label.Split(' ').LastOrDefault() ?? string.Empty;
                if (d.Temp is not null && !lhmDiskNames.Contains(shortLetter, StringComparison.Ordinal))
                {
                    allTemperatures.Add(new TemperatureSensor("Disco", d.Label, $"IOCTL > {d.Label}", d.Temp.Value));
                }
            }
        }
        else
        {
            if (mahmSensors.Count > 0)
            {
                allTemperatures.AddRange(mahmSensors);
            }

            if (gpuData.GpuTemp > 0.0 && !allTemperatures.Any(s => s.Category == "GPU"))
            {
                allTemperatures.Add(new TemperatureSensor("GPU", $"{gpuData.Name} (Core)", $"GPU > {gpuData.Name}", gpuData.GpuTemp));
            }

            foreach (DiskDriveMetrics d in disksInfo)
            {
                if (d.Temp is not null)
                {
                    allTemperatures.Add(new TemperatureSensor("Disco", d.Label, $"IOCTL > {d.Label}", d.Temp.Value));
                }
            }
        }

        // 7. Uptime
        long uptimeSeconds = Environment.TickCount64 / 1000;
        long days = uptimeSeconds / 86400;
        long hours = (uptimeSeconds % 86400) / 3600;
        long mins = (uptimeSeconds % 3600) / 60;
        string uptimeStr = $"{days}d {hours}h {mins}m";

        _lastSampleTime = now;

        var summaryTemps = new List<SummaryTempItem>();
        if (cpuTemp is not null)
        {
            summaryTemps.Add(new SummaryTempItem("CPU", (int)Math.Round(cpuTemp.Value)));
        }
        if (gpuData.GpuTemp > 0.0)
        {
            summaryTemps.Add(new SummaryTempItem("GPU", (int)Math.Round(gpuData.GpuTemp)));
        }
        foreach (DiskDriveMetrics d in disksInfo)
        {
            if (d.Temp is not null)
            {
                summaryTemps.Add(new SummaryTempItem(d.Label, (int)Math.Round(d.Temp.Value)));
            }
        }

        string sensorSrcStr = lhmOk
            ? "LHM on"
            : mahmCpuTemp is not null
                ? "Afterburner"
                : "LHM off";

        return new MetricsSnapshot(
            new CpuMetrics(CpuName, currentClockGhz, PhysicalCores, LogicalThreads, overallCpu, perCoreCpu, cpuTemp, cpuTempSource),
            topCpu,
            pdhSample.TopGpu,
            topRam,
            pdhSample.TopDisk,
            topNet,
            gpuData,
            new RamMetrics(ramUsedGb, ramTotalGb, ramPercent),
            new DiskIoMetrics(Formatters.FormatBytesSpeed(diskReadSpeed), Formatters.FormatBytesSpeed(diskWriteSpeed), diskReadSpeed + diskWriteSpeed),
            disksInfo,
            new NetworkMetrics(Formatters.FormatBytesSpeed(netRecvSpeed), Formatters.FormatBytesSpeed(netSentSpeed), netRecvSpeed, netSentSpeed),
            lhmOk,
            summaryTemps,
            allTemperatures,
            new FooterMetrics(totalProcsCount, uptimeStr, sensorSrcStr));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pdhMonitor.Dispose();
        _httpClient.Dispose();
    }
}
