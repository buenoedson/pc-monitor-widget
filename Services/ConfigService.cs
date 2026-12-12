using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Services;

/// <summary>
/// Gerenciamento de configurações locais (config.json) e inicialização no Registro do Windows.
/// </summary>
public static class ConfigService
{
    private const string RegRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "PCMonitorWidget";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly string ConfigFilePath = Path.Combine(AppContext.BaseDirectory, "config.json");

    public static AppConfig LoadConfig()
    {
        var cfg = new AppConfig();
        if (File.Exists(ConfigFilePath))
        {
            try
            {
                string json = File.ReadAllText(ConfigFilePath, Utf8NoBom);
                AppConfig? loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    cfg = loaded;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.Error.WriteLine($"WARNING [ConfigService] Falha ao carregar {ConfigFilePath}: {ex.Message}");
            }
        }

        cfg.StartWithWindows = IsAutostartEnabled();
        return cfg;
    }

    public static void SaveConfig(AppConfig cfg)
    {
        try
        {
            string json = JsonSerializer.Serialize(cfg, JsonOptions);
            File.WriteAllText(ConfigFilePath, json, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"WARNING [ConfigService] Falha ao salvar {ConfigFilePath}: {ex.Message}");
        }
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegRunKey, writable: false);
            return key?.GetValue(AppName) is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Console.Error.WriteLine($"WARNING [ConfigService] Falha ao consultar registro de inicialização: {ex.Message}");
            return false;
        }
    }

    public static bool SetAutostartWindows(bool enable)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string launchCmd = $"\"{exePath}\"";
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegRunKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RegRunKey, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enable)
            {
                key.SetValue(AppName, launchCmd, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Console.Error.WriteLine($"WARNING [ConfigService] Falha ao atualizar registro de inicialização: {ex.Message}");
            return false;
        }
    }
}
