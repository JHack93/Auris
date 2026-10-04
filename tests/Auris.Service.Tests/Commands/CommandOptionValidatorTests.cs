using Auris.Service.Commands;

namespace Auris.Service.Tests.Commands;

/// <summary>docs/service/05-command-surface.md §5 ("declared option schema per command").</summary>
public class CommandOptionValidatorTests
{
    private static ParsedCommand Parse(string line)
    {
        Assert.True(CommandParser.TryParse(line, out var command, out _));
        return command!;
    }

    [Fact]
    public void RejectsUnknownOption()
    {
        var command = Parse("list-pods --bogus");

        Assert.False(CommandOptionValidator.TryValidate("list-pods", command, [], out var error));
        Assert.Contains("Unknown option --bogus", error);
    }

    [Fact]
    public void RequiresDeclaredRequiredOptions()
    {
        var command = Parse("pair --serial X");
        var schema = new[] { CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Text("endpoint", required: true) };

        Assert.False(CommandOptionValidator.TryValidate("pair", command, schema, out var error));
        Assert.Contains("--endpoint", error);
    }

    [Fact]
    public void OptionalOptionsMayBeAbsent()
    {
        var command = Parse("get-setting");
        var schema = new[] { CommandOptionDefinition.Text("key") };

        Assert.True(CommandOptionValidator.TryValidate("get-setting", command, schema, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("abc")]
    public void RejectsOutOfRangeOrNonNumericValue(string level)
    {
        var command = Parse($"set-volume --serial X --level {level}");
        var schema = new[] { CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Range("level", 0, 100) };

        Assert.False(CommandOptionValidator.TryValidate("set-volume", command, schema, out var error));
        Assert.Contains("--level", error);
    }

    [Fact]
    public void AcceptsNumberWithinRange()
    {
        var command = Parse("set-volume --serial X --level 40");
        var schema = new[] { CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Range("level", 0, 100) };

        Assert.True(CommandOptionValidator.TryValidate("set-volume", command, schema, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void RejectsValueOutsideDeclaredChoices()
    {
        var command = Parse("set-mute --serial X --state maybe");
        var schema = new[] { CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.OneOf("state", true, "on", "off", "toggle") };

        Assert.False(CommandOptionValidator.TryValidate("set-mute", command, schema, out var error));
        Assert.Contains("--state", error);
    }

    [Fact]
    public void ChoiceMatchIsCaseInsensitive()
    {
        var command = Parse("set-mute --serial X --state On");
        var schema = new[] { CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.OneOf("state", true, "on", "off", "toggle") };

        Assert.True(CommandOptionValidator.TryValidate("set-mute", command, schema, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void EmptyStringSatisfiesARequiredTextOption()
    {
        var command = Parse("set-name --serial X --name \"\"");
        var schema = new[] { CommandOptionDefinition.Text("serial"), CommandOptionDefinition.Text("name", required: true) };

        Assert.True(CommandOptionValidator.TryValidate("set-name", command, schema, out var error));
        Assert.Null(error);
    }
}
