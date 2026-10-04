using System.Collections;
using System.Globalization;
using System.Text;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;

namespace Auris.Service.Pipe;

/// <summary>
/// Human-readable output for manual PowerShell use (docs/service/05-command-surface.md §5). First line is <c>OK</c> or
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
        if (record is not null)
        {
            AppendProperties(sb, record, indent: "  ");
        }
    }

    /// <summary>
    /// One record's properties, one <c>key: value</c> per line. A value that is itself a record — or a list of them —
    /// is written as an indented block rather than through <c>ToString()</c>, which would emit the compiler-generated
    /// <c>Type { A = 1, B = 2 }</c> form and lose the format entirely (docs/service/21-pipe-surface-audit.md §21: the diagnostics DTOs are the first to nest).
    /// </summary>
    private static void AppendProperties(StringBuilder sb, object record, string indent)
    {
        foreach (var property in record.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            var key = ToKebab(property.Name);
            var value = property.GetValue(record);
            switch (value)
            {
                case not null when IsComposite(value):
                    sb.Append(indent).Append(key).Append(":\n");
                    AppendProperties(sb, value, indent + "  ");
                    break;

                // A list whose items are records: one indented, bulleted block each. A list of scalars stays inline.
                case IEnumerable items and not string when items.Cast<object?>().Any(IsComposite):
                    sb.Append(indent).Append(key).Append(":\n");
                    foreach (var item in items.Cast<object?>().Where(i => i is not null))
                    {
                        sb.Append(indent).Append("  - ");
                        AppendFirstAndRest(sb, item!, indent + "    ");
                    }

                    break;

                case IEnumerable empty and not string when !empty.Cast<object?>().Any():
                    sb.Append(indent).Append(key).Append(": (none)\n");
                    break;

                default:
                    sb.Append(indent).Append(key).Append(": ").Append(FormatValue(value)).Append('\n');
                    break;
            }
        }
    }

    /// <summary>Writes a list item's first property on the bullet line and the rest aligned under it.</summary>
    private static void AppendFirstAndRest(StringBuilder sb, object item, string indent)
    {
        var block = new StringBuilder();
        AppendProperties(block, item, indent);
        var lines = block.ToString().TrimEnd('\n').Split('\n');
        sb.Append(lines[0].TrimStart()).Append('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            sb.Append(lines[i]).Append('\n');
        }
    }

    /// <summary>
    /// True for a value that has its own properties worth printing. Everything with a sensible flat rendering —
    /// text, numbers, enums, <c>Guid</c>, <c>DateTimeOffset</c>, <c>TimeSpan</c> — is <see cref="IFormattable"/> or
    /// handled above it, so this is narrow by construction rather than by a type list that would need maintaining.
    /// </summary>
    private static bool IsComposite(object? value) =>
        value is not (null or string or bool or Enum or IFormattable or IEnumerable);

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
