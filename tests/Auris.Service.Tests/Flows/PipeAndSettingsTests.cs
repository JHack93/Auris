using System.Globalization;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Settings;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>docs/service/03-macro-architecture.md §3.8 (settings), §3.9–§3.11 and docs/service/05-command-surface.md §5 (pipe surface), over a real named pipe.</summary>
public class PipeAndSettingsTests
{
    [Fact]
    public async Task TextMode_ServesHumanReadableResponses()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));
        await using var pipe = await host.ConnectAsync();
        using var client = new LineClient(pipe);

        await client.SendAsync("status");
        var status = await client.ReadTextResponseAsync();
        Assert.Equal("OK", status[0]);
        Assert.Contains("  phase: ready", status);

        await client.SendAsync("frobnicate");
        Assert.StartsWith("ERROR unknown-command", (await client.ReadTextResponseAsync())[0]);

        await client.SendAsync("pair --serial");
        Assert.StartsWith("ERROR invalid-arguments", (await client.ReadTextResponseAsync())[0]);
    }

    [Fact]
    public async Task JsonMode_CorrelatesResponses_AndPushesEvents_UntilServiceStops()
    {
        var host = await AurisTestHost.StartAsync();
        await using var pipe = await host.ConnectAsync();
        using var client = new LineClient(pipe);

        await client.SendAsync("mode --output json");
        Assert.Equal("ok", (await client.ReadJsonAsync())!.RootElement.GetProperty("status").GetString());

        await client.SendAsync("""{"type":"request","id":"42","command":"list-pods"}""");
        using (var response = await client.ReadJsonAsync("response"))
        {
            Assert.Equal("42", response.RootElement.GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Array, response.RootElement.GetProperty("data").ValueKind);
        }

        host.Pods.PlugIn("POD-1");
        using (var pushed = await client.ReadJsonAsync("event", e => e.GetProperty("event").GetString() == PipeEventNames.PodChanged))
        {
            Assert.Equal("POD-1", pushed.RootElement.GetProperty("data").GetProperty("serial").GetString());
        }

        var stoppingEvent = client.ReadJsonAsync("event", e => e.GetProperty("event").GetString() == PipeEventNames.ServiceStopping);
        await host.StopAsync();
        using (var stopping = await stoppingEvent)
        {
            Assert.NotNull(stopping);
        }

        await host.DisposeAsync();
    }

    [Fact]
    public async Task PerCommandOutputOverride_AppliesToThatResponseOnly()
    {
        await using var host = await AurisTestHost.StartAsync();
        await using var pipe = await host.ConnectAsync();
        using var client = new LineClient(pipe);

        // Text-mode connection (the default) — a single command can still ask for a JSON reply...
        await client.SendAsync("list-pods --output json");
        using (var json = await client.ReadJsonAsync())
        {
            Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        }

        // ...without it sticking to the connection: the next command, with no override, is text again.
        await client.SendAsync("status");
        var status = await client.ReadTextResponseAsync();
        Assert.Equal("OK", status[0]);
    }

    [Fact]
    public async Task JsonEnvelope_AlwaysAnswersInJson_RegardlessOfConnectionMode()
    {
        await using var host = await AurisTestHost.StartAsync();
        await using var pipe = await host.ConnectAsync();
        using var client = new LineClient(pipe);

        // Connection is still in the default text mode — never switched with `mode --output json`.
        await client.SendAsync("""{"type":"request","id":"7","command":"status"}""");
        using var response = await client.ReadJsonAsync("response");
        Assert.Equal("7", response.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public async Task UnknownOption_IsRejected_NotSilentlyIgnored()
    {
        await using var host = await AurisTestHost.StartAsync();

        var result = await host.RunAsync("list-pods --bogus");

        Assert.Equal(CommandStatus.InvalidArguments, result.Status);
        Assert.Contains("Unknown option --bogus", result.Message);
    }

    [Fact]
    public async Task HelpForOneVerb_ReturnsItsDeclaration()
    {
        await using var host = await AurisTestHost.StartAsync();

        var pair = await host.RunOkAsync("help --verb pair");
        var info = Assert.IsType<Auris.Contracts.Pipe.CommandInfo>(pair.Data);
        Assert.Equal("pair", info.Verb);
        Assert.Contains(info.Options, o => o.Name == "serial" && o.Required);

        var missing = await host.RunAsync("help --verb nope");
        Assert.Equal(CommandStatus.NotFound, missing.Status);
    }

    [Fact]
    public async Task OverlongLine_IsRejected_AndConnectionClosed()
    {
        await using var host = await AurisTestHost.StartAsync();
        await using var pipe = await host.ConnectAsync();
        using var client = new LineClient(pipe);

        // Not awaited up front: the server stops reading mid-line, so the write may only complete once the pipe closes.
        var send = client.SendAsync(new string('x', PipeProtocol.MaxLineBytes + 10));

        Assert.StartsWith("ERROR invalid-arguments", (await client.ReadTextResponseAsync())[0]);
        Assert.Null(await client.ReadLineAsync());
        try
        {
            await send;
        }
        catch (IOException)
        {
            // Either outcome is fine: the bytes fit the pipe buffer, or the write failed when the server closed.
        }
    }

    [Fact]
    public async Task SetSetting_PersistsAndNotifies()
    {
        await using var host = await AurisTestHost.StartAsync();
        var settings = host.Services.GetRequiredService<ISettingsManager>();
        var notified = new TaskCompletionSource<ServiceSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.Changed += s => notified.TrySetResult(s);

        var result = await host.RunOkAsync("set-setting --key log-verbosity --value debug");

        Assert.Equal("debug", ((SettingInfo)result.Data!).Value);
        Assert.Equal(LogVerbosity.Debug, (await notified.Task.WaitAsync(TimeSpan.FromSeconds(5))).LogVerbosity);
        Assert.Contains("debug", await File.ReadAllTextAsync(Path.Combine(host.DataDirectory, "settings.json")));
        await host.Events.WaitForAsync(PipeEventNames.SettingChanged);

        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("set-setting --key log-verbosity --value loud")).Status);
        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync("set-setting --key nope --value 1")).Status);
        Assert.Single((IReadOnlyList<SettingInfo>)(await host.RunOkAsync("get-setting --key log-verbosity")).Data!);
    }

    [Fact]
    public async Task GetSetting_ExposesFullSelfDescribingMetadata()
    {
        await using var host = await AurisTestHost.StartAsync();

        var all = (IReadOnlyList<SettingInfo>)(await host.RunOkAsync("get-setting")).Data!;

        // Two logging settings in a normal release — detail and retention, the only ones a user is asked about. A build
        // carrying the dev surface adds the deeper logging knobs (file size, Event Log detail), still under Logging but
        // flagged as developer tools, plus change-timeout-ms (docs/service/18-release-variants.md §18.2) and require-active-console-session (docs/service/10-security.md §10.2).
#if AURIS_DEV_TOOLS
        // Plus the D3 developer tunables (2026-09-24), all under Developer; the debug-bridge one only where the bridge is;
        // the firmware update's three waits (docs/service/23-pod-firmware-update.md §23, 2026-10-03); and Pod setup's detection timeout and
        // erase block (docs/root/05-interoperability.md §5.8, 2026-10-07); and the tunables transfer's two waits (docs/root/05-interoperability.md §5.3, 2026-10-13).
#if AURIS_DEBUG_BRIDGE
        Assert.Equal(26, all.Count);
#else
        Assert.Equal(25, all.Count);
#endif
        Assert.All(all.Where(s => s.Category == SettingCategory.Developer), s => Assert.True(s.IsDeveloperTool));
        // Backlog D4: every Developer setting names its scope; nothing outside Developer does.
        Assert.All(all.Where(s => s.Category == SettingCategory.Developer), s => Assert.NotNull(s.Scope));
        Assert.All(all.Where(s => s.Category != SettingCategory.Developer), s => Assert.Null(s.Scope));
        Assert.Equal(SettingScope.Service, Assert.Single(all, s => s.Key == "rejected-devices-capacity").Scope);

        var changeTimeout = Assert.Single(all, s => s.Key == "change-timeout-ms");
        Assert.Equal(SettingCategory.Developer, changeTimeout.Category);
        Assert.Equal(SettingScope.PodService, changeTimeout.Scope);

        var console = Assert.Single(all, s => s.Key == "require-active-console-session");
        Assert.Equal(SettingCategory.Developer, console.Category);
        Assert.Equal("true", console.Default);
        Assert.Equal(SettingScope.NexusService, console.Scope);

        var fileSize = Assert.Single(all, s => s.Key == LoggingSettings.MaxFileSizeKey);
        Assert.Equal(SettingCategory.Logging, fileSize.Category);
        Assert.True(fileSize.IsDeveloperTool);
        Assert.True(Assert.Single(all, s => s.Key == "event-log-verbosity").IsDeveloperTool);
        Assert.All(all.Where(s => !s.IsDeveloperTool), s => Assert.Equal(SettingCategory.Logging, s.Category));
#else
        Assert.Equal(2, all.Count);
        Assert.DoesNotContain(all, s => s.Key == "change-timeout-ms");
        Assert.DoesNotContain(all, s => s.Key == "require-active-console-session");
        Assert.DoesNotContain(all, s => s.Key == LoggingSettings.MaxFileSizeKey);
        Assert.DoesNotContain(all, s => s.Key == "event-log-verbosity");
        Assert.All(all, s => Assert.Equal(SettingCategory.Logging, s.Category));
#endif
        Assert.All(all.Where(s => s.Key is LoggingSettings.VerbosityKey or LoggingSettings.RetentionDaysKey),
            s => Assert.False(s.IsDeveloperTool));

        var logVerbosity = Assert.Single(all, s => s.Key == "log-verbosity");
        Assert.Equal(SettingCategory.Logging, logVerbosity.Category);
        Assert.Equal(SettingOwner.Service, logVerbosity.Owner);
        Assert.Equal("choice", logVerbosity.Type);
        Assert.Equal("warning", logVerbosity.Default);
        Assert.Contains("debug", logVerbosity.AllowedValues!);

        var retention = Assert.Single(all, s => s.Key == "log-retention-days");
        Assert.Equal(SettingCategory.Logging, retention.Category);
        Assert.Equal("number", retention.Type);
        Assert.Equal(1, retention.Min);
        Assert.Equal(365, retention.Max);
        Assert.Equal("14", retention.Default);
    }

    [Theory]
    [InlineData("log-retention-days", "0")]
    [InlineData("log-retention-days", "366")]
    [InlineData("log-retention-days", "abc")]
#if AURIS_DEV_TOOLS
    [InlineData("change-timeout-ms", "50")]
    [InlineData("change-timeout-ms", "999999")]
    [InlineData("require-active-console-session", "yes")]
#endif
    public async Task SetSetting_RejectsOutOfRangeOrInvalidValues(string key, string value)
    {
        await using var host = await AurisTestHost.StartAsync();

        var result = await host.RunAsync($"set-setting --key {key} --value {value}");

        Assert.Equal(CommandStatus.InvalidArguments, result.Status);
    }

    [Fact]
    public async Task ResetSetting_RestoresTheRecordDefault()
    {
        await using var host = await AurisTestHost.StartAsync();

        // log-retention-days: a setting every build declares (the file size is developer-only now).
        await host.RunOkAsync("set-setting --key log-retention-days --value 200");
        var listed = (IReadOnlyList<SettingInfo>)(await host.RunOkAsync("get-setting --key log-retention-days")).Data!;
        Assert.Equal("200", listed[0].Value);

        var reset = await host.RunOkAsync("reset-setting --key log-retention-days");
        var info = (SettingInfo)reset.Data!;
        Assert.Equal("14", info.Value);
        Assert.Equal(info.Default, info.Value);

        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync("reset-setting --key nope")).Status);
    }

#if AURIS_DEV_TOOLS
    [Fact]
    public async Task RestartSetting_IsSavedButReportedAsPendingUntilARestart()
    {
        await using var host = await AurisTestHost.StartAsync();

        // A restart setting takes effect only at the next start: saved now, reported with the value still running.
        var saved = (SettingInfo)(await host.RunOkAsync($"set-setting --key pipe-max-line-bytes --value 16384")).Data!;
        Assert.Equal("16384", saved.Value);
        Assert.Equal(PipeProtocol.MaxLineBytes.ToString(CultureInfo.InvariantCulture), saved.RunningValue);
        Assert.True(saved.IsRestartPending);

        // Setting it back to the running value clears the pending state.
        var back = (SettingInfo)(await host.RunOkAsync(
            $"set-setting --key pipe-max-line-bytes --value {PipeProtocol.MaxLineBytes}")).Data!;
        Assert.Null(back.RunningValue);

        // A live setting is never pending.
        var live = (SettingInfo)(await host.RunOkAsync("set-setting --key pod-detach-drain-ms --value 1500")).Data!;
        Assert.False(live.RequiresRestart);
        Assert.Null(live.RunningValue);
    }
#endif

    private sealed class LineClient(Stream stream) : IDisposable
    {
        private readonly StreamReader _reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        private readonly StreamWriter _writer = new(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };


        public Task SendAsync(string line) => _writer.WriteLineAsync(line);

        public async Task<string?> ReadLineAsync() =>
            await _reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));

        public async Task<List<string>> ReadTextResponseAsync()
        {
            var lines = new List<string>();
            while (await ReadLineAsync() is { Length: > 0 } line)
            {
                lines.Add(line);
            }

            return lines;
        }

        public async Task<JsonDocument> ReadJsonAsync(string? type = null, Func<JsonElement, bool>? predicate = null)
        {
            while (true)
            {
                var line = await ReadLineAsync() ?? throw new EndOfStreamException();
                var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if ((type is null || root.GetProperty("type").GetString() == type) && (predicate is null || predicate(root)))
                {
                    return document;
                }

                document.Dispose();
            }
        }

        public void Dispose()
        {
            _reader.Dispose();
            try
            {
                _writer.Dispose();
            }
            catch (IOException)
            {
                // The server legitimately closed the pipe (service stopped / connection dropped).
            }
        }
    }
}
