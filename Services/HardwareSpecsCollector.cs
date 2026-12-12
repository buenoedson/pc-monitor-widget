using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PCMonitorWidget.Interop;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Services;

/// <summary>
/// Coleta marca, modelo e especificações detalhadas de hardware combinando PowerShell CIM/Storage e fallbacks nativos Win32/Registro.
/// </summary>
public static class HardwareSpecsCollector
{
    private static readonly Dictionary<string, string> EdidManufacturers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SAM"] = "Samsung",
        ["DEL"] = "Dell",
        ["GSM"] = "LG",
        ["LGD"] = "LG Display",
        ["AOC"] = "AOC",
        ["ACI"] = "ASUS",
        ["AUS"] = "ASUS",
        ["MSI"] = "MSI",
        ["BNQ"] = "BenQ",
        ["PHL"] = "Philips",
        ["ACR"] = "Acer",
        ["HPN"] = "HP",
        ["HWP"] = "HP",
        ["LEN"] = "Lenovo",
        ["GBT"] = "Gigabyte",
        ["GIG"] = "Gigabyte",
        ["VSC"] = "ViewSonic",
        ["IVM"] = "iiyama",
        ["ENC"] = "EIZO",
        ["SNY"] = "Sony",
        ["SEC"] = "Samsung",
        ["BOE"] = "BOE",
        ["CMN"] = "Innolux",
        ["AUO"] = "AU Optronics",
        ["HYO"] = "Hyundai",
        ["NEC"] = "NEC",
        ["SHP"] = "Sharp",
        ["TOS"] = "Toshiba",
        ["PIO"] = "Pioneer",
        ["HSD"] = "HannStar"
    };

    public static async Task<HardwareSpecsReport> CollectAsync(CancellationToken ct = default)
    {
        return await Task.Run(() => CollectInternalAsync(ct), ct);
    }

    private static async Task<HardwareSpecsReport> CollectInternalAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using JsonDocument? cimDoc = await QueryCimBundleAsync(ct);
        JsonElement root = cimDoc?.RootElement ?? default;

        var groups = new List<SpecGroup>();

        AddGroupIfAny(groups, "PROCESSADOR (CPU)", "#38bdf8", BuildCpuItems(root));
        AddGroupIfAny(groups, "PLACA DE VÍDEO (GPU)", "#10b981", await BuildGpuItemsAsync(root, ct));
        AddGroupIfAny(groups, "PLACA-MÃE & BIOS", "#f43f5e", BuildMotherboardAndBiosItems(root));
        AddGroupIfAny(groups, "MEMÓRIA RAM", "#a855f7", BuildRamItems(root));
        AddGroupIfAny(groups, "ARMAZENAMENTO", "#f59e0b", BuildStorageItems(root));
        AddGroupIfAny(groups, "REDE", "#06b6d4", BuildNetworkItems(root));
        AddGroupIfAny(groups, "MONITORES", "#60a5fa", BuildMonitorItems(root));
        AddGroupIfAny(groups, "ÁUDIO", "#ec4899", BuildAudioItems(root));
        AddGroupIfAny(groups, "SISTEMA", "#94a3b8", BuildSystemItems(root));

        return new HardwareSpecsReport(DateTime.Now, groups);
    }

    private static void AddGroupIfAny(List<SpecGroup> groups, string category, string colorHex, List<SpecItem> items)
    {
        if (items.Count > 0)
        {
            groups.Add(new SpecGroup(category, colorHex, items));
        }
    }

    private static async Task<JsonDocument?> QueryCimBundleAsync(CancellationToken ct)
    {
        const string psScript =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
            "$bundle = [ordered]@{ " +
            "OS = @(Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue | Select-Object Caption, Version, BuildNumber, OSArchitecture); " +
            "CS = @(Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue | Select-Object Manufacturer, Model, SystemFamily, TotalPhysicalMemory); " +
            "CPU = @(Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object Manufacturer, Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed, SocketDesignation, L2CacheSize, L3CacheSize, Architecture); " +
            "MB = @(Get-CimInstance Win32_BaseBoard -ErrorAction SilentlyContinue | Select-Object Manufacturer, Product, Version); " +
            "BIOS = @(Get-CimInstance Win32_BIOS -ErrorAction SilentlyContinue | Select-Object Manufacturer, SMBIOSBIOSVersion, ReleaseDate); " +
            "RAM = @(Get-CimInstance Win32_PhysicalMemory -ErrorAction SilentlyContinue | Select-Object Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, ConfiguredVoltage, SMBIOSMemoryType, MemoryType, DeviceLocator, BankLabel, FormFactor); " +
            "RAMArray = @(Get-CimInstance Win32_PhysicalMemoryArray -ErrorAction SilentlyContinue | Select-Object MemoryDevices, MaxCapacityEx, MaxCapacity); " +
            "GPU = @(Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Select-Object AdapterCompatibility, Name, VideoProcessor, AdapterRAM, DriverVersion, DriverDate, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate, PNPDeviceID); " +
            "Disks = @(Get-PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName, Manufacturer, Model, MediaType, BusType, Size, HealthStatus, OperationalStatus, FirmwareVersion); " +
            "Net = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Select-Object Name, InterfaceDescription, LinkSpeed, Status, MediaType); " +
            "Audio = @(Get-CimInstance Win32_SoundDevice -ErrorAction SilentlyContinue | Select-Object Manufacturer, Name, Status); " +
            "Monitors = @(Get-CimInstance -Namespace root\\wmi -ClassName WmiMonitorID -ErrorAction SilentlyContinue | Select-Object ManufacturerName, UserFriendlyName, ProductCodeID, YearOfManufacture) " +
            "}; " +
            "$bundle | ConvertTo-Json -Depth 5 -Compress";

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
            psi.ArgumentList.Add(psScript);

            proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(10000);

            Task<string> readTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = (await readTask).Trim();

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            return JsonDocument.Parse(stdout);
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

            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    // --- 1. CPU ---
    private static List<SpecItem> BuildCpuItems(JsonElement root)
    {
        var items = new List<SpecItem>();
        foreach (JsonElement cpu in EnumerateArray(root, "CPU"))
        {
            string name = CleanSpaces(GetString(cpu, "Name"));
            string manufacturer = MapCpuVendor(GetString(cpu, "Manufacturer"), name);
            long? cores = GetInt64(cpu, "NumberOfCores");
            long? threads = GetInt64(cpu, "NumberOfLogicalProcessors");
            long? maxMhz = GetInt64(cpu, "MaxClockSpeed");
            string socket = GetString(cpu, "SocketDesignation");
            long? l2Kb = GetInt64(cpu, "L2CacheSize");
            long? l3Kb = GetInt64(cpu, "L3CacheSize");

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", manufacturer);
            AddIfValid(fields, "Modelo", name);
            if (cores > 0 || threads > 0)
            {
                fields.Add(new SpecField("Núcleos / Threads", $"{cores ?? 0} núcleos / {threads ?? Environment.ProcessorCount} threads"));
            }
            if (maxMhz > 0)
            {
                fields.Add(new SpecField("Clock Base / Máx.", string.Create(CultureInfo.InvariantCulture, $"{maxMhz.Value / 1000.0:F2} GHz ({maxMhz.Value} MHz)")));
            }
            AddIfValid(fields, "Socket", socket);
            if (l2Kb > 0)
            {
                fields.Add(new SpecField("Cache L2", FormatCacheKb(l2Kb.Value)));
            }
            if (l3Kb > 0)
            {
                fields.Add(new SpecField("Cache L3", FormatCacheKb(l3Kb.Value)));
            }

            string title = string.IsNullOrWhiteSpace(name) ? "Processador" : name;
            items.Add(new SpecItem(title, manufacturer, fields));
        }

        if (items.Count == 0)
        {
            using RegistryKey? key = OpenHklm(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string name = CleanSpaces(key?.GetValue("ProcessorNameString")?.ToString());
            string vendor = MapCpuVendor(key?.GetValue("VendorIdentifier")?.ToString(), name);
            int? mhz = key?.GetValue("~MHz") is int m ? m : null;
            int threads = Math.Max(1, Environment.ProcessorCount);

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", vendor);
            AddIfValid(fields, "Modelo", name);
            fields.Add(new SpecField("Threads Lógicas", $"{threads}"));
            if (mhz is > 0)
            {
                fields.Add(new SpecField("Clock Nominal", string.Create(CultureInfo.InvariantCulture, $"{mhz.Value / 1000.0:F2} GHz ({mhz.Value} MHz)")));
            }

            items.Add(new SpecItem(string.IsNullOrWhiteSpace(name) ? "Processador Windows" : name, vendor, fields));
        }

        return items;
    }

    // --- 2. GPU ---
    private static async Task<List<SpecItem>> BuildGpuItemsAsync(JsonElement root, CancellationToken ct)
    {
        var items = new List<SpecItem>();
        (string Name, double VramMb, string Driver)? nvidia = await QueryNvidiaSmiInfoAsync(ct);
        List<(string Name, ulong VramBytes, string Driver, string DriverDate)> regGpus = ReadRegistryDisplayAdapters();

        foreach (JsonElement gpu in EnumerateArray(root, "GPU"))
        {
            string name = CleanSpaces(GetString(gpu, "Name"));
            string vendor = NormalizeGpuVendor(GetString(gpu, "AdapterCompatibility"), name);
            string driver = GetString(gpu, "DriverVersion");
            string driverDate = FormatCimDate(GetString(gpu, "DriverDate"));
            long? wmiVram = GetInt64(gpu, "AdapterRAM");
            long? resW = GetInt64(gpu, "CurrentHorizontalResolution");
            long? resH = GetInt64(gpu, "CurrentVerticalResolution");
            long? refresh = GetInt64(gpu, "CurrentRefreshRate");

            ulong? realVramBytes = null;
            if (nvidia is not null && name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            {
                realVramBytes = (ulong)(nvidia.Value.VramMb * 1024.0 * 1024.0);
                if (string.IsNullOrWhiteSpace(driver))
                {
                    driver = nvidia.Value.Driver;
                }
            }

            if (realVramBytes is null)
            {
                foreach ((string RegName, ulong RegVram, string RegDriver, string RegDate) reg in regGpus)
                {
                    if (reg.RegVram > 0 && !string.IsNullOrEmpty(name) &&
                        (reg.RegName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                         reg.RegName.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                         name.Contains(reg.RegName, StringComparison.OrdinalIgnoreCase)))
                    {
                        realVramBytes = reg.RegVram;
                        break;
                    }
                }
            }

            if (realVramBytes is null && wmiVram is > 0)
            {
                realVramBytes = (ulong)wmiVram.Value;
            }

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", vendor);
            AddIfValid(fields, "Modelo", name);
            if (realVramBytes is > 0)
            {
                fields.Add(new SpecField("VRAM Dedicada", FormatBytesBinary(realVramBytes.Value)));
            }
            AddIfValid(fields, "Versão do Driver", driver);
            AddIfValid(fields, "Data do Driver", driverDate);
            if (resW is > 0 && resH is > 0)
            {
                string resStr = refresh is > 0 ? $"{resW} × {resH} @ {refresh} Hz" : $"{resW} × {resH}";
                fields.Add(new SpecField("Modo Atual", resStr));
            }

            items.Add(new SpecItem(string.IsNullOrWhiteSpace(name) ? "Adaptador de Vídeo" : name, vendor, fields));
        }

        if (items.Count == 0 && regGpus.Count > 0)
        {
            foreach ((string regName, ulong regVram, string regDriver, string regDate) in regGpus)
            {
                string vendor = NormalizeGpuVendor(string.Empty, regName);
                ulong vram = regVram;
                string driver = regDriver;
                if (nvidia is not null && regName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                {
                    vram = (ulong)(nvidia.Value.VramMb * 1024.0 * 1024.0);
                    if (string.IsNullOrWhiteSpace(driver))
                    {
                        driver = nvidia.Value.Driver;
                    }
                }

                var fields = new List<SpecField>();
                AddIfValid(fields, "Marca", vendor);
                AddIfValid(fields, "Modelo", regName);
                if (vram > 0)
                {
                    fields.Add(new SpecField("VRAM Dedicada", FormatBytesBinary(vram)));
                }
                AddIfValid(fields, "Versão do Driver", driver);
                AddIfValid(fields, "Data do Driver", regDate);

                items.Add(new SpecItem(regName, vendor, fields));
            }
        }
        else if (items.Count == 0 && nvidia is not null)
        {
            var fields = new List<SpecField>
            {
                new("Marca", "NVIDIA"),
                new("Modelo", nvidia.Value.Name),
                new("VRAM Dedicada", FormatBytesBinary((ulong)(nvidia.Value.VramMb * 1024.0 * 1024.0))),
                new("Versão do Driver", nvidia.Value.Driver)
            };
            items.Add(new SpecItem(nvidia.Value.Name, "NVIDIA", fields));
        }

        return items;
    }

    // --- 3. Placa-mãe & BIOS ---
    private static List<SpecItem> BuildMotherboardAndBiosItems(JsonElement root)
    {
        var items = new List<SpecItem>();

        string mbVendor = string.Empty;
        string mbModel = string.Empty;
        string mbVersion = string.Empty;
        foreach (JsonElement mb in EnumerateArray(root, "MB"))
        {
            mbVendor = CleanSpaces(GetString(mb, "Manufacturer"));
            mbModel = CleanSpaces(GetString(mb, "Product"));
            mbVersion = CleanSpaces(GetString(mb, "Version"));
            break;
        }

        string biosVendor = string.Empty;
        string biosVersion = string.Empty;
        string biosDate = string.Empty;
        foreach (JsonElement bios in EnumerateArray(root, "BIOS"))
        {
            biosVendor = CleanSpaces(GetString(bios, "Manufacturer"));
            biosVersion = CleanSpaces(GetString(bios, "SMBIOSBIOSVersion"));
            biosDate = FormatCimDate(GetString(bios, "ReleaseDate"));
            break;
        }

        using RegistryKey? regBios = OpenHklm(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (regBios is not null)
        {
            if (string.IsNullOrWhiteSpace(mbVendor))
            {
                mbVendor = CleanSpaces(regBios.GetValue("BaseBoardManufacturer")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(mbModel))
            {
                mbModel = CleanSpaces(regBios.GetValue("BaseBoardProduct")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(mbVersion))
            {
                mbVersion = CleanSpaces(regBios.GetValue("BaseBoardVersion")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(biosVendor))
            {
                biosVendor = CleanSpaces(regBios.GetValue("BIOSVendor")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(biosVersion))
            {
                biosVersion = CleanSpaces(regBios.GetValue("BIOSVersion")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(biosDate))
            {
                biosDate = CleanSpaces(regBios.GetValue("BIOSReleaseDate")?.ToString());
            }
        }

        var mbFields = new List<SpecField>();
        AddIfValid(mbFields, "Fabricante", mbVendor);
        AddIfValid(mbFields, "Modelo", mbModel);
        AddIfValid(mbFields, "Revisão / Versão", mbVersion);
        if (mbFields.Count > 0)
        {
            string title = !string.IsNullOrWhiteSpace(mbModel) ? mbModel : "Placa-mãe";
            items.Add(new SpecItem(title, mbVendor, mbFields));
        }

        var biosFields = new List<SpecField>();
        AddIfValid(biosFields, "Fabricante BIOS", biosVendor);
        AddIfValid(biosFields, "Versão BIOS", biosVersion);
        AddIfValid(biosFields, "Data da BIOS", biosDate);
        if (biosFields.Count > 0)
        {
            items.Add(new SpecItem("Firmware / BIOS", biosVendor, biosFields));
        }

        return items;
    }

    // --- 4. Memória RAM ---
    private static List<SpecItem> BuildRamItems(JsonElement root)
    {
        var items = new List<SpecItem>();
        var modules = new List<JsonElement>();
        ulong totalModuleBytes = 0;

        foreach (JsonElement mem in EnumerateArray(root, "RAM"))
        {
            modules.Add(mem);
            long? cap = GetInt64(mem, "Capacity");
            if (cap is > 0)
            {
                totalModuleBytes += (ulong)cap.Value;
            }
        }

        long? totalSlots = null;
        long? maxCapacityKb = null;
        foreach (JsonElement arr in EnumerateArray(root, "RAMArray"))
        {
            totalSlots = GetInt64(arr, "MemoryDevices");
            maxCapacityKb = GetInt64(arr, "MaxCapacityEx") ?? GetInt64(arr, "MaxCapacity");
            break;
        }

        if (totalModuleBytes == 0)
        {
            var memStatus = new NativeMethods.MemoryStatusEx
            {
                dwLength = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
            };
            if (NativeMethods.GlobalMemoryStatusEx(ref memStatus))
            {
                totalModuleBytes = memStatus.ullTotalPhys;
            }
        }

        if (totalModuleBytes > 0 || modules.Count > 0)
        {
            var summaryFields = new List<SpecField>();
            if (totalModuleBytes > 0)
            {
                summaryFields.Add(new SpecField("Capacidade Total", FormatBytesBinary(totalModuleBytes)));
            }
            if (modules.Count > 0 || totalSlots is > 0)
            {
                string slotsText = totalSlots is > 0
                    ? $"{modules.Count} de {totalSlots.Value} slots em uso"
                    : $"{modules.Count} módulo(s) detectado(s)";
                summaryFields.Add(new SpecField("Slots", slotsText));
            }
            if (maxCapacityKb is > 0)
            {
                summaryFields.Add(new SpecField("Máx. Suportado", FormatBytesBinary((ulong)maxCapacityKb.Value * 1024UL)));
            }

            items.Add(new SpecItem("Resumo de Memória", null, summaryFields));
        }

        int idx = 1;
        foreach (JsonElement mem in modules)
        {
            string slot = CleanSpaces(GetString(mem, "DeviceLocator"));
            if (string.IsNullOrWhiteSpace(slot))
            {
                slot = CleanSpaces(GetString(mem, "BankLabel"));
            }
            if (string.IsNullOrWhiteSpace(slot))
            {
                slot = $"Módulo {idx}";
            }

            string manufacturer = CleanSpaces(GetString(mem, "Manufacturer"));
            string partNumber = CleanSpaces(GetString(mem, "PartNumber"));
            long? capacity = GetInt64(mem, "Capacity");
            long? speed = GetInt64(mem, "ConfiguredClockSpeed") ?? GetInt64(mem, "Speed");
            long? voltageMv = GetInt64(mem, "ConfiguredVoltage");
            long? smbiosType = GetInt64(mem, "SMBIOSMemoryType") ?? GetInt64(mem, "MemoryType");
            long? formFactor = GetInt64(mem, "FormFactor");

            string typeStr = MapMemoryType(smbiosType);
            string formStr = MapFormFactor(formFactor);

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", manufacturer);
            AddIfValid(fields, "Modelo / Part Number", partNumber);
            if (capacity is > 0)
            {
                fields.Add(new SpecField("Capacidade", FormatBytesBinary((ulong)capacity.Value)));
            }
            AddIfValid(fields, "Tipo", typeStr);
            if (speed is > 0)
            {
                fields.Add(new SpecField("Frequência", $"{speed.Value} MT/s"));
            }
            if (voltageMv is > 0)
            {
                fields.Add(new SpecField("Tensão", string.Create(CultureInfo.InvariantCulture, $"{voltageMv.Value / 1000.0:F2} V")));
            }
            AddIfValid(fields, "Formato", formStr);

            string capLabel = capacity is > 0 ? FormatBytesBinary((ulong)capacity.Value) : string.Empty;
            string title = !string.IsNullOrWhiteSpace(capLabel) ? $"{slot} · {capLabel} {typeStr}".Trim() : slot;
            string? subtitle = string.Join(" · ", new[] { manufacturer, partNumber }.Where(s => !string.IsNullOrWhiteSpace(s)));
            items.Add(new SpecItem(title, string.IsNullOrWhiteSpace(subtitle) ? null : subtitle, fields));
            idx++;
        }

        return items;
    }

    // --- 5. Armazenamento ---
    private static List<SpecItem> BuildStorageItems(JsonElement root)
    {
        var items = new List<SpecItem>();

        foreach (JsonElement disk in EnumerateArray(root, "Disks"))
        {
            string friendly = CleanSpaces(GetString(disk, "FriendlyName"));
            string manufacturer = CleanSpaces(GetString(disk, "Manufacturer"));
            string model = CleanSpaces(GetString(disk, "Model"));
            string mediaType = CleanSpaces(GetString(disk, "MediaType"));
            string busType = CleanSpaces(GetString(disk, "BusType"));
            long? size = GetInt64(disk, "Size");
            string health = CleanSpaces(GetString(disk, "HealthStatus"));
            string firmware = CleanSpaces(GetString(disk, "FirmwareVersion"));

            if (string.IsNullOrWhiteSpace(manufacturer) && !string.IsNullOrWhiteSpace(friendly))
            {
                manufacturer = InferStorageVendor(friendly);
            }

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", manufacturer);
            AddIfValid(fields, "Modelo", string.IsNullOrWhiteSpace(model) ? friendly : model);
            AddIfValid(fields, "Tipo de Mídia", mediaType);
            AddIfValid(fields, "Barramento / Interface", busType);
            if (size is > 0)
            {
                fields.Add(new SpecField("Capacidade", FormatBytesDecimal((ulong)size.Value)));
            }
            AddIfValid(fields, "Saúde", health);
            AddIfValid(fields, "Firmware", firmware);

            string title = !string.IsNullOrWhiteSpace(friendly) ? friendly : (!string.IsNullOrWhiteSpace(model) ? model : "Unidade Física");
            items.Add(new SpecItem(title, string.IsNullOrWhiteSpace(mediaType) ? busType : $"{mediaType} · {busType}".Trim(' ', '·'), fields));
        }

        if (items.Count == 0)
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is DriveType.CDRom or DriveType.NoRootDirectory || !drive.IsReady)
                {
                    continue;
                }

                try
                {
                    var fields = new List<SpecField>
                    {
                        new("Unidade", drive.Name.TrimEnd('\\')),
                        new("Sistema de Arquivos", drive.DriveFormat),
                        new("Capacidade Total", FormatBytesDecimal((ulong)drive.TotalSize)),
                        new("Espaço Livre", FormatBytesDecimal((ulong)drive.TotalFreeSpace))
                    };
                    string title = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? $"Volume {drive.Name.TrimEnd('\\')}"
                        : $"{drive.VolumeLabel} ({drive.Name.TrimEnd('\\')})";
                    items.Add(new SpecItem(title, drive.DriveType.ToString(), fields));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ignora unidade inacessível
                }
            }
        }

        return items;
    }

    // --- 6. Rede ---
    private static List<SpecItem> BuildNetworkItems(JsonElement root)
    {
        var items = new List<SpecItem>();

        foreach (JsonElement nic in EnumerateArray(root, "Net"))
        {
            string name = CleanSpaces(GetString(nic, "Name"));
            string desc = CleanSpaces(GetString(nic, "InterfaceDescription"));
            string speed = CleanSpaces(GetString(nic, "LinkSpeed"));
            string status = CleanSpaces(GetString(nic, "Status"));

            string vendor = InferNicVendor(desc);
            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", vendor);
            AddIfValid(fields, "Modelo / Controlador", desc);
            AddIfValid(fields, "Velocidade de Link", speed);
            AddIfValid(fields, "Status", status);

            items.Add(new SpecItem(string.IsNullOrWhiteSpace(desc) ? name : desc, name, fields));
        }

        if (items.Count == 0)
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }

                    string vendor = InferNicVendor(ni.Description);
                    var fields = new List<SpecField>();
                    AddIfValid(fields, "Marca", vendor);
                    AddIfValid(fields, "Modelo / Controlador", ni.Description);
                    if (ni.Speed > 0)
                    {
                        fields.Add(new SpecField("Velocidade de Link", FormatLinkSpeed(ni.Speed)));
                    }
                    fields.Add(new SpecField("Status", ni.OperationalStatus.ToString()));

                    items.Add(new SpecItem(ni.Description, ni.Name, fields));
                }
            }
            catch (NetworkInformationException)
            {
                // Ignora erro transitório
            }
        }

        return items;
    }

    // --- 7. Monitores ---
    private static List<SpecItem> BuildMonitorItems(JsonElement root)
    {
        var items = new List<SpecItem>();
        foreach (JsonElement mon in EnumerateArray(root, "Monitors"))
        {
            string mfgCode = DecodeUInt16String(mon, "ManufacturerName");
            string modelName = DecodeUInt16String(mon, "UserFriendlyName");
            string productCode = DecodeUInt16String(mon, "ProductCodeID");
            long? year = GetInt64(mon, "YearOfManufacture");

            string brand = EdidManufacturers.TryGetValue(mfgCode, out string? mapped) ? mapped : mfgCode;
            string model = !string.IsNullOrWhiteSpace(modelName) ? modelName : productCode;

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", brand);
            AddIfValid(fields, "Modelo", model);
            AddIfValid(fields, "Código EDID", mfgCode);
            if (year is > 1990)
            {
                fields.Add(new SpecField("Ano de Fabricação", year.Value.ToString(CultureInfo.InvariantCulture)));
            }

            if (fields.Count > 0)
            {
                string title = string.IsNullOrWhiteSpace(model) ? "Monitor" : model;
                items.Add(new SpecItem(title, brand, fields));
            }
        }

        return items;
    }

    // --- 8. Áudio ---
    private static List<SpecItem> BuildAudioItems(JsonElement root)
    {
        var items = new List<SpecItem>();
        foreach (JsonElement audio in EnumerateArray(root, "Audio"))
        {
            string name = CleanSpaces(GetString(audio, "Name"));
            string manufacturer = CleanSpaces(GetString(audio, "Manufacturer"));
            string status = CleanSpaces(GetString(audio, "Status"));

            var fields = new List<SpecField>();
            AddIfValid(fields, "Marca", manufacturer);
            AddIfValid(fields, "Modelo / Dispositivo", name);
            AddIfValid(fields, "Status", status);

            if (fields.Count > 0)
            {
                items.Add(new SpecItem(string.IsNullOrWhiteSpace(name) ? "Dispositivo de Áudio" : name, manufacturer, fields));
            }
        }

        return items;
    }

    // --- 9. Sistema ---
    private static List<SpecItem> BuildSystemItems(JsonElement root)
    {
        string osCaption = string.Empty;
        string osVersion = string.Empty;
        string osBuild = string.Empty;
        string osArch = string.Empty;
        foreach (JsonElement os in EnumerateArray(root, "OS"))
        {
            osCaption = CleanSpaces(GetString(os, "Caption"));
            osVersion = CleanSpaces(GetString(os, "Version"));
            osBuild = CleanSpaces(GetString(os, "BuildNumber"));
            osArch = CleanSpaces(GetString(os, "OSArchitecture"));
            break;
        }

        string sysManufacturer = string.Empty;
        string sysModel = string.Empty;
        string sysFamily = string.Empty;
        foreach (JsonElement cs in EnumerateArray(root, "CS"))
        {
            sysManufacturer = CleanSpaces(GetString(cs, "Manufacturer"));
            sysModel = CleanSpaces(GetString(cs, "Model"));
            sysFamily = CleanSpaces(GetString(cs, "SystemFamily"));
            break;
        }

        using RegistryKey? ntVer = OpenHklm(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string displayVer = CleanSpaces(ntVer?.GetValue("DisplayVersion")?.ToString());
        if (string.IsNullOrWhiteSpace(osCaption))
        {
            osCaption = CleanSpaces(ntVer?.GetValue("ProductName")?.ToString());
            if (string.IsNullOrWhiteSpace(osCaption))
            {
                osCaption = RuntimeInformation.OSDescription;
            }
        }
        if (string.IsNullOrWhiteSpace(osBuild))
        {
            osBuild = CleanSpaces(ntVer?.GetValue("CurrentBuildNumber")?.ToString());
        }
        if (ntVer?.GetValue("UBR") is int ubr && !string.IsNullOrWhiteSpace(osBuild))
        {
            osBuild = $"{osBuild}.{ubr}";
        }
        if (string.IsNullOrWhiteSpace(osArch))
        {
            osArch = RuntimeInformation.OSArchitecture.ToString();
        }

        using RegistryKey? regBios = OpenHklm(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (regBios is not null)
        {
            if (string.IsNullOrWhiteSpace(sysManufacturer))
            {
                sysManufacturer = CleanSpaces(regBios.GetValue("SystemManufacturer")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(sysModel))
            {
                sysModel = CleanSpaces(regBios.GetValue("SystemProductName")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(sysFamily))
            {
                sysFamily = CleanSpaces(regBios.GetValue("SystemFamily")?.ToString());
            }
        }

        var fields = new List<SpecField>();
        AddIfValid(fields, "Sistema Operacional", osCaption);
        AddIfValid(fields, "Versão", displayVer);
        AddIfValid(fields, "Build", string.IsNullOrWhiteSpace(osVersion) ? osBuild : $"{osVersion} (Build {osBuild})");
        AddIfValid(fields, "Arquitetura", osArch);
        AddIfValid(fields, "Fabricante do Sistema", sysManufacturer);
        AddIfValid(fields, "Modelo do Sistema", sysModel);
        AddIfValid(fields, "Família", sysFamily);

        return new List<SpecItem>
        {
            new(string.IsNullOrWhiteSpace(osCaption) ? "Windows" : osCaption, sysManufacturer, fields)
        };
    }

    // --- Helpers de enriquecimento e fallback ---
    private static async Task<(string Name, double VramMb, string Driver)?> QueryNvidiaSmiInfoAsync(CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total,driver_version --format=csv,noheader,nounits",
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
            timeoutCts.CancelAfter(1000);

            Task<string> readTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = (await readTask).Trim();

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            string[] parts = stdout.Split('\n')[0].Split(',');
            if (parts.Length >= 3 &&
                double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double vramMb))
            {
                return (parts[0].Trim(), vramMb, parts[2].Trim());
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
            // nvidia-smi ausente ou indisponível
        }
        finally
        {
            proc?.Dispose();
        }

        return null;
    }

    private static List<(string Name, ulong VramBytes, string Driver, string DriverDate)> ReadRegistryDisplayAdapters()
    {
        var list = new List<(string, ulong, string, string)>();
        const string classKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using RegistryKey? root = OpenHklm(classKey);
        if (root is null)
        {
            return list;
        }

        foreach (string subName in root.GetSubKeyNames())
        {
            if (subName.Length != 4 || !subName.All(char.IsDigit))
            {
                continue;
            }

            using RegistryKey? sub = root.OpenSubKey(subName, writable: false);
            if (sub is null)
            {
                continue;
            }

            string desc = CleanSpaces(sub.GetValue("DriverDesc")?.ToString());
            if (string.IsNullOrWhiteSpace(desc))
            {
                desc = CleanSpaces(sub.GetValue("HardwareInformation.AdapterString")?.ToString());
            }
            if (string.IsNullOrWhiteSpace(desc))
            {
                continue;
            }

            ulong vram = 0;
            object? qwObj = sub.GetValue("HardwareInformation.qwMemorySize");
            if (qwObj is long lVal && lVal > 0)
            {
                vram = (ulong)lVal;
            }
            else if (qwObj is byte[] bytes && bytes.Length >= 8)
            {
                vram = BitConverter.ToUInt64(bytes, 0);
            }
            else if (sub.GetValue("HardwareInformation.MemorySize") is int iVal && iVal > 0)
            {
                vram = (uint)iVal;
            }

            string driverVer = CleanSpaces(sub.GetValue("DriverVersion")?.ToString());
            string driverDate = CleanSpaces(sub.GetValue("DriverDate")?.ToString());
            list.Add((desc, vram, driverVer, driverDate));
        }

        return list;
    }

    private static RegistryKey? OpenHklm(string subKey)
    {
        try
        {
            return Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static IEnumerable<JsonElement> EnumerateArray(JsonElement root, string propName)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(propName, out JsonElement prop))
        {
            yield break;
        }

        if (prop.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    yield return item;
                }
            }
        }
        else if (prop.ValueKind == JsonValueKind.Object)
        {
            yield return prop;
        }
    }

    private static string GetString(JsonElement obj, string propName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out JsonElement prop))
        {
            return string.Empty;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? string.Empty,
            JsonValueKind.Number => prop.ToString(),
            _ => string.Empty
        };
    }

    private static long? GetInt64(JsonElement obj, string propName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long val))
        {
            return val;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string DecodeUInt16String(JsonElement obj, string propName)
    {
        if (obj.ValueKind != JsonValueKind.Object ||
            !obj.TryGetProperty(propName, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (JsonElement elem in prop.EnumerateArray())
        {
            if (elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out int code) && code > 0)
            {
                sb.Append((char)code);
            }
        }

        return CleanSpaces(sb.ToString());
    }

    private static void AddIfValid(List<SpecField> fields, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string trimmed = value.Trim();
        if (trimmed.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Default string", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        fields.Add(new SpecField(label, trimmed));
    }

    private static string CleanSpaces(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return string.Join(' ', input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string MapCpuVendor(string? rawVendor, string name)
    {
        string v = (rawVendor ?? string.Empty).Trim();
        if (v.Contains("AuthenticAMD", StringComparison.OrdinalIgnoreCase) || name.Contains("AMD", StringComparison.OrdinalIgnoreCase))
        {
            return "AMD";
        }
        if (v.Contains("GenuineIntel", StringComparison.OrdinalIgnoreCase) || name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return "Intel";
        }

        return v;
    }

    private static string NormalizeGpuVendor(string rawVendor, string name)
    {
        string combined = $"{rawVendor} {name}";
        if (combined.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || combined.Contains("GeForce", StringComparison.OrdinalIgnoreCase))
        {
            return "NVIDIA";
        }
        if (combined.Contains("AMD", StringComparison.OrdinalIgnoreCase) || combined.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
        {
            return "AMD";
        }
        if (combined.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return "Intel";
        }

        return CleanSpaces(rawVendor);
    }

    private static string MapMemoryType(long? smbiosType)
    {
        return smbiosType switch
        {
            20 => "DDR",
            21 => "DDR2",
            24 => "DDR3",
            26 => "DDR4",
            30 => "LPDDR4",
            34 => "DDR5",
            35 => "LPDDR5",
            _ => string.Empty
        };
    }

    private static string MapFormFactor(long? formFactor)
    {
        return formFactor switch
        {
            8 => "DIMM",
            12 => "SODIMM",
            _ => string.Empty
        };
    }

    private static string InferStorageVendor(string friendlyName)
    {
        string[] known =
        {
            "Samsung", "Kingston", "Western Digital", "WD", "SanDisk", "Crucial", "Seagate",
            "Corsair", "ADATA", "XPG", "PNY", "Sabrent", "Micron", "Kioxia", "Toshiba",
            "Intel", "Lexar", "TeamGroup", "Patriot", "SK hynix", "Gigabyte", "MSI", "ASUS"
        };

        foreach (string k in known)
        {
            if (friendlyName.Contains(k, StringComparison.OrdinalIgnoreCase))
            {
                return k == "WD" ? "Western Digital" : k;
            }
        }

        return string.Empty;
    }

    private static string InferNicVendor(string desc)
    {
        string[] known = { "Realtek", "Intel", "MediaTek", "Qualcomm", "Broadcom", "Killer", "Marvell", "TP-Link", "ASUS" };
        foreach (string k in known)
        {
            if (desc.Contains(k, StringComparison.OrdinalIgnoreCase))
            {
                return k;
            }
        }

        return string.Empty;
    }

    private static string FormatCimDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        // Formato CIM JSON /Date(ms)/ ou ISO 8601
        if (raw.StartsWith("/Date(", StringComparison.Ordinal) && raw.EndsWith(")/", StringComparison.Ordinal))
        {
            string inner = raw[6..^2];
            int plusIdx = inner.IndexOfAny(new[] { '+', '-' });
            if (plusIdx > 0)
            {
                inner = inner[..plusIdx];
            }
            if (long.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms))
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }
        }

        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime dt))
        {
            return dt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        return raw;
    }

    private static string FormatCacheKb(long kb)
    {
        if (kb >= 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{kb / 1024.0:F1} MB");
        }

        return $"{kb} KB";
    }

    private static string FormatBytesBinary(ulong bytes)
    {
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        if (gb >= 1.0)
        {
            return Math.Abs(gb - Math.Round(gb)) < 0.05
                ? string.Create(CultureInfo.InvariantCulture, $"{gb:F0} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{gb:F1} GB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):F0} MB");
    }

    private static string FormatBytesDecimal(ulong bytes)
    {
        double tb = bytes / 1_000_000_000_000.0;
        if (tb >= 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tb:F2} TB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000_000_000.0:F0} GB");
    }

    private static string FormatLinkSpeed(long bitsPerSec)
    {
        if (bitsPerSec >= 1_000_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSec / 1_000_000_000.0:F1} Gbps");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSec / 1_000_000.0:F0} Mbps");
    }
}
