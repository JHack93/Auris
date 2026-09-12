using System.Collections;
using System.Globalization;
using System.Text;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;

namespace Auris.Service.Pipe;

/// <summary>
/// Human-readable output for manual PowerShell use (src/Auris.Service/CLAUDE.md §5). First line is <c>OK</c> or
/// <c>ERROR &lt;status&gt;</c>; each record is a block of <c>key: value</c> lines; an empty line terminates the response.
/// </summary>
public static class TextResponseFormatter
{
    public static string Format(CommandResult result)
    {
        var sb = new StringBuilder();
        sb.Append(result.IsOk ? "OK" : $"ERROR {ToKebab(result.Status.ToString())}");
        if (result.Message is not null)
        {
            sb.Append(": ").Append(result.Message);
        }

        sb.Append('\n');

        switch (result.Data)
        {
            case null:
                break;
            case IEnumerable items and not string:
                var any = false;
                foreach (var item in items)
                {
                    AppendRecord(sb, item);
                    any = true;
                }

                if (!any)
                {
                    sb.Append("(none)\n");
                }

                break;
            default:
                AppendRecord(sb, result.Data);
                break;
        }

        // Terminates the response for line-reading clients: the response itself never contains an empty line.
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    private static void AppendRecord(StringBuilder sb, object? record)
    {
        sb.Append("---\n");
        if (record is null)
        {
            return;
        }

        foreach (var property in record.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            sb.Append("  ").Append(ToKebab(property.Name)).Append(": ").Append(FormatValue(property.GetValue(record))).Append('\n');
        }
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "-",
        string s => s,
        bool b => b ? "yes" : "no",
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        Enum e => ToKebab(e.ToString()),
        IEnumerable items => string.Join(", ", items.Cast<object?>().Select(FormatValue)),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "-",
    };

    private static string ToKebab(string name) => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(name);
}
