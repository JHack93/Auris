using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Auris.Service.Commands;

/// <summary>A verb-first command line: <c>verb --key value --flag</c> (docs/service/05-command-surface.md §5).</summary>
public sealed record ParsedCommand(string Verb, IReadOnlyDictionary<string, string?> Options)
{
    public bool Has(string key) => Options.ContainsKey(key);

    public string? Get(string key) => Options.TryGetValue(key, out var value) ? value : null;

    public string Require(string key) =>
        Options.TryGetValue(key, out var value) && value is not null
            ? value
            : throw new CommandArgumentException($"Missing required option --{key} <value>.");
}

public sealed class CommandArgumentException(string message) : Exception(message);

/// <summary>
/// Stateless, dependency-free tokenizer. Chosen provisionally over System.CommandLine (open item,
/// docs/service/14-open-items.md §14) because the grammar is tiny and parsing happens server-side per line.
/// </summary>
public static class CommandParser
{
    public static bool TryParse(string line, [NotNullWhen(true)] out ParsedCommand? command, [NotNullWhen(false)] out string? error)
    {
        command = null;

        if (!TryTokenize(line, out var tokens, out error))
        {
            return false;
        }

        if (tokens.Count == 0)
        {
            error = "Empty command.";
            return false;
        }

        var verb = tokens[0];
        if (verb.StartsWith("--", StringComparison.Ordinal))
        {
            error = "A command must start with a verb, not an option.";
            return false;
        }

        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
            {
                error = $"Unexpected positional argument '{token}'. Use --key value.";
                return false;
            }

            var key = token[2..];
            string? value = null;
            if (i + 1 < tokens.Count && !tokens[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = tokens[++i];
            }

            if (!options.TryAdd(key, value))
            {
                error = $"Option --{key} specified more than once.";
                return false;
            }
        }

        command = new ParsedCommand(verb.ToLowerInvariant(), options);
        error = null;
        return true;
    }

    private static bool TryTokenize(string line, out List<string> tokens, [NotNullWhen(false)] out string? error)
    {
        tokens = [];
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\')
                {
                    current.Append(line[++i]);
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }

        if (inQuotes)
        {
            error = "Unterminated quoted string.";
            return false;
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        error = null;
        return true;
    }
}
