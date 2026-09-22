using Auris.Nexus.Client;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Client;

public class NexusPipeConnectionTests
{
    /// <summary>
    /// The reconnect supervisor and NexusClient.DisposeAsync can both dispose the same dropped connection. The second
    /// call used to throw ObjectDisposedException out of the client's own DisposeAsync (seen intermittently in
    /// KeepsRetryingAfterAConnectTimeout_AndRecoversWhenServiceReturns).
    /// </summary>
    [Fact]
    public async Task DisposingTwice_IsHarmless()
    {
        var connection = new NexusPipeConnection($"auris-nexus-test-{Guid.NewGuid():N}", _ => { }, NullLogger.Instance);

        await connection.DisposeAsync();
        await connection.DisposeAsync();

        Assert.True(connection.Closed.IsCompleted);
    }

    /// <summary>Disposing both at once — the actual shape of the race — must not throw either.</summary>
    [Fact]
    public async Task ConcurrentDisposes_AreHarmless()
    {
        for (var i = 0; i < 50; i++)
        {
            var connection = new NexusPipeConnection($"auris-nexus-test-{Guid.NewGuid():N}", _ => { }, NullLogger.Instance);
            await Task.WhenAll(
                Task.Run(async () => await connection.DisposeAsync()),
                Task.Run(async () => await connection.DisposeAsync()));
        }
    }
}
