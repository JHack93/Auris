using Auris.Contracts.Pipe;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auris.Service.Tests.Persistence;

/// <summary>docs/service/03-macro-architecture.md §3.7 (Major.Minor schema versioning) and docs/service/17-audio-endpoint-identity.md §17.1 (what an audio entity persists).</summary>
public class PersistenceSchemaTests
{
    private static (JsonFilePersistenceManager Manager, string StateFile) Create()
    {
        var directory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var paths = new AurisPaths(Options.Create(new AurisOptions { DataDirectory = directory }));
        var manager = new JsonFilePersistenceManager(
            paths, TimeProvider.System, new ServiceDiagnostics(TimeProvider.System), NullLogger<JsonFilePersistenceManager>.Instance);
        return (manager, paths.StateFile);
    }

    [Fact]
    public async Task RoundTrip_WritesMajorMinor_AndKeepsTheAudioIdentitySnapshot()
    {
        var (manager, file) = Create();
        var audioId = Guid.NewGuid();
        var container = Guid.NewGuid();
        var state = new PersistedState(
            PersistedState.CurrentSchemaVersion,
            [new PersistedPod("POD-1", "Desk", audioId)],
            [new PersistedAudio(audioId, "StreamCam (Logitech StreamCam)", AudioFlow.Capture, "Cam", @"USB\VID_046D&PID_0893\F2A37825", container,
                "StreamCam", "Logitech StreamCam", @"\global#65537", 4)]);

        await manager.SaveAsync(state, CancellationToken.None);
        var json = await File.ReadAllTextAsync(file);
        var loaded = await manager.LoadAsync(CancellationToken.None);

        Assert.Contains("\"schemaVersion\": \"3.0\"", json);
        Assert.DoesNotContain("endpointId", json, StringComparison.OrdinalIgnoreCase); // the raw ID is live-only (docs/service/17-audio-endpoint-identity.md §17.1)
        Assert.Equal(state.Pods, loaded.Pods);
        Assert.Equal(state.Audios, loaded.Audios);
    }

    [Fact]
    public async Task NewerMinor_IsReadLeniently_IgnoringUnknownFields()
    {
        var (manager, file) = Create();
        var audioId = Guid.NewGuid();
        await File.WriteAllTextAsync(file, $$"""
            {
              "schemaVersion": "3.7",
              "futureTopLevel": { "x": 1 },
              "pods": [ { "serial": "POD-1", "pairedAudioId": "{{audioId}}", "futureField": true } ],
              "audios": [ { "id": "{{audioId}}", "friendlyName": "Mic", "flow": "capture", "futureField": 3 } ]
            }
            """);

        var loaded = await manager.LoadAsync(CancellationToken.None);

        Assert.Equal(new SchemaVersion(3, 7), loaded.SchemaVersion);
        Assert.Equal(audioId, Assert.Single(loaded.Pods).PairedAudioId);
        var audio = Assert.Single(loaded.Audios);
        Assert.Null(audio.HardwareInstanceId);
        Assert.Null(audio.ContainerId);
    }

    [Fact]
    public async Task MigratedFromBefore21_WithoutTheIdentityFields_IsReadWithThemEmpty()
    {
        var (manager, file) = Create();
        var audioId = Guid.NewGuid();
        await File.WriteAllTextAsync(file, $$"""
            { "schemaVersion": "3.0", "pods": [],
              "audios": [ { "id": "{{audioId}}", "friendlyName": "Mic", "flow": "capture", "hardwareInstanceId": "USB\\VID_1&PID_2\\SN" } ] }
            """);

        var audio = Assert.Single((await manager.LoadAsync(CancellationToken.None)).Audios);

        Assert.Equal(@"USB\VID_1&PID_2\SN", audio.HardwareInstanceId);
        Assert.Null(audio.Slot);
        Assert.Null(audio.EndpointName);
    }

    [Fact]
    public async Task OlderMinor_WithMissingCollections_IsDefaulted()
    {
        var (manager, file) = Create();
        await File.WriteAllTextAsync(file, """{ "schemaVersion": "3.0" }""");

        var loaded = await manager.LoadAsync(CancellationToken.None);

        Assert.Empty(loaded.Pods);
        Assert.Empty(loaded.Audios);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "pods": [], "audios": [] }""")] // the flat integer that predates Major.Minor
    [InlineData("""{ "schemaVersion": "2.3", "pods": [], "audios": [] }""")] // a 0.x file the installer did not migrate
    [InlineData("""{ "schemaVersion": "4.0", "pods": [], "audios": [] }""")]
    public async Task OtherMajor_FailsFast_AndLeavesTheFileUntouched(string content)
    {
        var (manager, file) = Create();
        await File.WriteAllTextAsync(file, content);

        var error = await Assert.ThrowsAsync<NotSupportedException>(() => manager.LoadAsync(CancellationToken.None));

        Assert.Contains("installer", error.Message);
        Assert.Equal(content, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task CorruptFile_IsQuarantined_AndStartsEmpty()
    {
        var (manager, file) = Create();
        await File.WriteAllTextAsync(file, """{ "schemaVersion": "two" }""");

        var loaded = await manager.LoadAsync(CancellationToken.None);

        Assert.Empty(loaded.Pods);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("2.0", true, 2, 0)]
    [InlineData("10.12", true, 10, 12)]
    [InlineData("2", false, 0, 0)]
    [InlineData("2.x", false, 0, 0)]
    [InlineData("-1.0", false, 0, 0)]
    [InlineData(null, false, 0, 0)]
    public void SchemaVersion_Parsing(string? text, bool ok, int major, int minor)
    {
        Assert.Equal(ok, SchemaVersion.TryParse(text, out var version));
        Assert.Equal(new SchemaVersion(major, minor), version);
    }
}
