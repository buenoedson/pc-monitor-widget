using System.Windows;
using System.Windows.Controls;
using PCMonitorWidget.Models;

namespace PCMonitorWidget.Controls;

public partial class DetailedTemperaturesControl : UserControl
{
    private readonly Dictionary<string, TemperatureGraphItem> _sensorItems = new(StringComparer.Ordinal);

    public DetailedTemperaturesControl()
    {
        InitializeComponent();
    }

    public void SetLhmPort(int port)
    {
        LblLhmHint.Text = $"Para ler temperaturas individuais dos núcleos da CPU, VRM da placa-mãe e SMART dos discos, inicie o LibreHardwareMonitor e ative Options > Remote Web Server > Run (porta {port}).";
    }

    public void UpdateTemperatures(
        IReadOnlyList<TemperatureSensor> allSensors,
        bool lhmConnected,
        bool hasCpuTemp)
    {
        LhmBanner.Visibility = lhmConnected || hasCpuTemp ? Visibility.Collapsed : Visibility.Visible;

        var currentKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (TemperatureSensor sensor in allSensors)
        {
            string key = string.IsNullOrEmpty(sensor.Path) ? $"{sensor.Category}_{sensor.Name}" : sensor.Path;
            currentKeys.Add(key);
            string displayName = $"[{sensor.Category}] {sensor.Name}";

            if (_sensorItems.TryGetValue(key, out TemperatureGraphItem? existing))
            {
                existing.UpdateTemperature(sensor.Value, displayName, sensor.Path);
                existing.Visibility = Visibility.Visible;
            }
            else
            {
                var created = new TemperatureGraphItem(displayName);
                created.UpdateTemperature(sensor.Value, displayName, sensor.Path);
                _sensorItems[key] = created;
                SensorsPanel.Children.Add(created);
            }
        }

        foreach ((string key, TemperatureGraphItem item) in _sensorItems)
        {
            if (!currentKeys.Contains(key))
            {
                item.Visibility = Visibility.Collapsed;
            }
        }
    }
}
