using System.Text;

namespace PCMonitorWidget.Models;

public sealed record SpecField(string Label, string Value);

public sealed record SpecItem(string Title, string? Subtitle, IReadOnlyList<SpecField> Fields);

public sealed record SpecGroup(string Category, string AccentColorHex, IReadOnlyList<SpecItem> Items);

public sealed record HardwareSpecsReport(DateTime CollectedAt, IReadOnlyList<SpecGroup> Groups)
{
    public string ToPlainText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ESPECIFICAÇÕES DE HARDWARE — Coletado em {CollectedAt:dd/MM/yyyy HH:mm:ss}");
        sb.AppendLine(new string('=', 60));

        foreach (SpecGroup group in Groups)
        {
            sb.AppendLine();
            sb.AppendLine($"[{group.Category}]");
            foreach (SpecItem item in group.Items)
            {
                sb.AppendLine($"  • {item.Title}");
                if (!string.IsNullOrWhiteSpace(item.Subtitle))
                {
                    sb.AppendLine($"    {item.Subtitle}");
                }

                foreach (SpecField field in item.Fields)
                {
                    sb.AppendLine($"    - {field.Label}: {field.Value}");
                }
            }
        }

        return sb.ToString().TrimEnd();
    }
}
