using System.Text.Json.Serialization;

namespace PCMonitorWidget.Models;

/// <summary>
/// Configurações persistentes da janela e inicialização com o Windows.
/// </summary>
public sealed class AppConfig
{
    [JsonPropertyName("x")]
    public double X { get; set; } = -1;

    [JsonPropertyName("y")]
    public double Y { get; set; } = -1;

    [JsonPropertyName("width")]
    public double Width { get; set; } = 360;

    [JsonPropertyName("height")]
    public double Height { get; set; } = 680;

    [JsonPropertyName("is_pinned")]
    public bool IsPinned { get; set; } = true;

    [JsonPropertyName("start_with_windows")]
    public bool StartWithWindows { get; set; }
}
