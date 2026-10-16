using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Pipe;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Pipe;

/// <summary>docs/service/10-security.md §10.1 — a refused client is told why before the pipe closes.</summary>
public class PipeRejectionTests
{
    [Fact]
    public async Task ARefusedClient_ReadsTheReasonAsJson_ThenTheEndOfThePipe()
    {
        var rejection = new ConnectionRejectedInfo(ConnectionRejectionReason.NotActiveConsoleSession, "not the console");
        await using var host = await AurisTestHost.StartAsync(
            services: s => s.AddSingleton<IPipeClientAuthorizer>(new RejectAll(rejection)));

        await using var client = await host.ConnectAsync();
        using var reader = new StreamReader(client, Encoding.UTF8);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var line = await reader.ReadLineAsync(timeout.Token);
        var @event = JsonSerializer.Deserialize<PipeEvent>(line!, PipeProtocol.JsonOptions)!;
        Assert.Equal(PipeEventNames.ConnectionRejected, @event.Event);
        var data = ((JsonElement)@event.Data!).Deserialize<ConnectionRejectedInfo>(PipeProtocol.JsonOptions);
        Assert.Equal(rejection, data);
        Assert.Contains("\"not-active-console-session\"", line);

        Assert.Null(await reader.ReadLineAsync(timeout.Token));
    }

    private sealed class RejectAll(ConnectionRejectedInfo rejection) : IPipeClientAuthorizer
    {
        public bool IsAllowed(NamedPipeServerStream pipe, [NotNullWhen(false)] out ConnectionRejectedInfo? result)
        {
            result = rejection;
            return false;
        }
    }
}
