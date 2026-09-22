using Auris.Nexus.Client;

namespace Auris.Nexus.Tests.Client;

/// <summary>
/// The quoting rules have to match Service's own tokenizer, not merely look reasonable — every case here is one
/// Service's parser would otherwise read differently than intended.
/// </summary>
public class CommandLineTests
{
    [Fact]
    public void LeavesSimpleValuesUnquoted() =>
        Assert.Equal("pair --serial POD-1 --endpoint audio-1", CommandLine.Build("pair", ("serial", "POD-1"), ("endpoint", "audio-1")));

    [Fact]
    public void QuotesValuesContainingSpaces() =>
        Assert.Equal("set-name --serial POD-1 --name \"Desk Pod\"", CommandLine.Build("set-name", ("serial", "POD-1"), ("name", "Desk Pod")));

    [Fact]
    public void EscapesQuotesAndBackslashes() =>
        Assert.Equal(@"set-name --name ""He said \""hi\"" C:\\x""", CommandLine.Build("set-name", ("name", "He said \"hi\" C:\\x")));

    [Fact]
    public void QuotesTheEmptyString_SoAClearedNameSurvives() =>
        Assert.Equal("set-name --serial POD-1 --name \"\"", CommandLine.Build("set-name", ("serial", "POD-1"), ("name", string.Empty)));

    [Fact]
    public void QuotesAValueThatLooksLikeAnOption() =>
        Assert.Equal("set-name --name \"--serial\"", CommandLine.Build("set-name", ("name", "--serial")));

    [Fact]
    public void OmitsNullOptions() =>
        Assert.Equal("get-setting", CommandLine.Build("get-setting", ("key", null)));
}
