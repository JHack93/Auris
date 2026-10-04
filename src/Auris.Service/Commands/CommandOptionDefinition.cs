namespace Auris.Service.Commands;

/// <summary>How a declared option's value is validated (docs/service/05-command-surface.md §5).</summary>
public enum CommandOptionType
{
    /// <summary>Any text, including empty (an explicit "" clears a value where the command allows it).</summary>
    String,

    /// <summary>A number, optionally bounded by <see cref="CommandOptionDefinition.Min"/>/<see cref="CommandOptionDefinition.Max"/>.</summary>
    Number,

    /// <summary>One of a fixed, case-insensitive set of values (<see cref="CommandOptionDefinition.Choices"/>).</summary>
    Choice,

    /// <summary>
    /// Present or absent, never valued: <c>--pods</c>, not <c>--pods yes</c>. Declared rather than approximated with an
    /// optional string so <c>help</c> tells a client to render a checkbox, and so a value is rejected instead of ignored.
    /// </summary>
    Flag,
}

/// <summary>
/// One option a command accepts (docs/service/05-command-surface.md §5: "declared option schema per command"). The router
/// validates every incoming command against its definition's options before the handler ever runs — see
/// <see cref="CommandOptionValidator"/>.
/// </summary>
public sealed record CommandOptionDefinition(
    string Name,
    bool Required,
    CommandOptionType Type = CommandOptionType.String,
    double? Min = null,
    double? Max = null,
    IReadOnlyList<string>? Choices = null)
{
    public static CommandOptionDefinition Text(string name, bool required = false) => new(name, required);

    public static CommandOptionDefinition Range(string name, double min, double max, bool required = true) =>
        new(name, required, CommandOptionType.Number, min, max);

    public static CommandOptionDefinition OneOf(string name, bool required, params string[] choices) =>
        new(name, required, CommandOptionType.Choice, Choices: choices);

    /// <summary>A valueless switch; never required, since requiring one would make it not a switch.</summary>
    public static CommandOptionDefinition Flag(string name) => new(name, Required: false, CommandOptionType.Flag);
}
