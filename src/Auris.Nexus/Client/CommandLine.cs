using System.Text;

namespace Auris.Nexus.Client;

/// <summary>
/// Builds the verb-first command strings Service's own parser reads (docs/service/05-command-surface.md §5). The JSON
/// envelope wraps this string, it does not structure it (docs/nexus/04-communication.md §4) — so quoting is Nexus's
/// problem, and it has to match Service's tokenizer exactly: double quotes delimit, backslash escapes a quote or a
/// backslash inside them.
/// </summary>
public static class CommandLine
{
    public static string Build(string verb, params (string Name, string? Value)[] options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        var builder = new StringBuilder(verb);
        foreach (var (name, value) in options)
        {
            if (value is null)
            {
                continue;
            }

            builder.Append(" --").Append(name).Append(' ').Append(Quote(value));
        }

        return builder.ToString();
    }

    /// <summary>A flag-shaped option: <c>--name</c> with no value (Service reads it as a present, null-valued key).</summary>
    public static string BuildFlag(string verb, string flag) => $"{verb} --{flag}";

    /// <summary>
    /// Quotes a value when the tokenizer would otherwise mis-read it: whitespace, quotes/backslashes, the empty
    /// string (which must survive as <c>""</c> — <c>set-name --name ""</c> is how a saved name is cleared), and
    /// anything starting with <c>--</c>, which the parser would take for the next option rather than this value.
    /// </summary>
    public static string Quote(string value)
    {
        var needsQuotes = value.Length == 0
            || value.StartsWith("--", StringComparison.Ordinal)
            || value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\\');

        if (!needsQuotes)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            if (c is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.Append('"').ToString();
    }
}
