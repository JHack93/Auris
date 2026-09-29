namespace Auris.Nexus.Resources;

/// <summary>
/// The third-party components the Auris PC software ships with, and their licences (src/Auris.Nexus/CLAUDE.md §5.8).
/// Each licence text is embedded from <c>Resources/Notices/</c>, so nothing is fetched to show it. Components used
/// only to build or test (CsWin32, xUnit, …) are not distributed and so are not listed. Add a row here whenever a
/// package that ships is added.
/// </summary>
public static class ThirdPartyNotices
{
    public static IReadOnlyList<Notice> All { get; } =
    [
        new(".NET, ASP.NET Core and Microsoft.Extensions", ".NET Foundation and Contributors", "MIT", "dotnet.txt"),
        new("Microsoft Edge WebView2", "Microsoft Corporation", "BSD-3-Clause", "webview2.txt"),
        new("Serilog", "Serilog Contributors", "Apache-2.0", "serilog.txt"),
        new("Fluent UI System Icons", "Microsoft Corporation", "MIT", "fluent-icons.txt"),
    ];

    public sealed record Notice(string Name, string Holder, string License, string TextFile)
    {
        public string ReadText()
        {
            using var stream = typeof(ThirdPartyNotices).Assembly.GetManifestResourceStream($"Auris.Nexus.Notices.{TextFile}")
                ?? throw new InvalidOperationException($"Licence text {TextFile} is not embedded.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
