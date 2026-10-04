using System.Globalization;

namespace Auris.Service.Commands;

/// <summary>
/// Validates a parsed command against its command's declared option schema (docs/service/05-command-surface.md §5): rejects
/// unknown options instead of silently ignoring them, requires the ones marked required, and type-checks the rest.
/// Runs once, generically, before a command handler ever sees the command — so no handler repeats this logic itself.
/// </summary>
public static class CommandOptionValidator
{
    public static bool TryValidate(string verb, ParsedCommand command, IReadOnlyList<CommandOptionDefinition> schema, out string? error)
    {
        var byName = schema.ToDictionary(o => o.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var key in command.Options.Keys)
        {
            if (!byName.ContainsKey(key))
            {
                error = $"Unknown option --{key} for '{verb}'. Try 'help --verb {verb}'.";
                return false;
            }
        }

        foreach (var option in schema)
        {
            var present = command.Has(option.Name);
            var value = command.Get(option.Name);

            if (!present || value is null)
            {
                if (option.Required)
                {
                    error = $"Missing required option --{option.Name} <value>.";
                    return false;
                }

                continue;
            }

            switch (option.Type)
            {
                case CommandOptionType.Number:
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        error = $"--{option.Name} must be a number.";
                        return false;
                    }

                    if (option.Min is { } min && number < min || option.Max is { } max && number > max)
                    {
                        error = $"--{option.Name} must be between {option.Min} and {option.Max}.";
                        return false;
                    }

                    break;

                case CommandOptionType.Choice:
                    if (option.Choices is null || !option.Choices.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        error = $"--{option.Name} must be one of: {string.Join(", ", option.Choices ?? [])}.";
                        return false;
                    }

                    break;

                case CommandOptionType.Flag:
                    // Present with a value: the caller believes it means something, and it does not. Say so (docs/service/05-command-surface.md §5's
                    // "a typo must be reported, not silently ignored" applied to the value rather than the name).
                    error = $"--{option.Name} is a flag and takes no value.";
                    return false;

                case CommandOptionType.String:
                default:
                    break;
            }
        }

        error = null;
        return true;
    }
}
