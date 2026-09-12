using Auris.Service.Commands;

namespace Auris.Service.Tests.Commands;

public class CommandParserTests
{
    [Fact]
    public void ParsesVerbAndOptions()
    {
        Assert.True(CommandParser.TryParse("Set-Name --serial ABC123 --name \"Mic Ufficio\"", out var command, out _));

        Assert.Equal("set-name", command.Verb);
        Assert.Equal("ABC123", command.Get("SERIAL"));
        Assert.Equal("Mic Ufficio", command.Get("name"));
    }

    [Fact]
    public void OptionWithoutValueIsAFlag()
    {
        Assert.True(CommandParser.TryParse("list-pods --verbose --serial X", out var command, out _));

        Assert.True(command.Has("verbose"));
        Assert.Null(command.Get("verbose"));
        Assert.Equal("X", command.Get("serial"));
    }

    [Fact]
    public void EmptyQuotedValueIsPreserved()
    {
        Assert.True(CommandParser.TryParse("set-name --serial X --name \"\"", out var command, out _));
        Assert.Equal("", command.Get("name"));
    }

    [Fact]
    public void EscapedQuotesInsideQuotedValue()
    {
        Assert.True(CommandParser.TryParse("set-name --name \"say \\\"hi\\\"\"", out var command, out _));
        Assert.Equal("say \"hi\"", command.Get("name"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("--serial X")]
    [InlineData("pair positional")]
    [InlineData("pair --serial A --serial B")]
    [InlineData("set-name --name \"unterminated")]
    public void RejectsMalformedInput(string line)
    {
        Assert.False(CommandParser.TryParse(line, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void RequireThrowsForMissingOption()
    {
        Assert.True(CommandParser.TryParse("pair --serial X", out var command, out _));
        Assert.Throws<CommandArgumentException>(() => command.Require("endpoint"));
    }
}
