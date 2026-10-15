#if AURIS_DEBUG_BRIDGE
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;
using Auris.Service.Hosting;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Discovery.DebugBridge;

/// <summary>
/// Debug-bridge discovery source (docs/service/09-debug-bridge.md §9): each connection on the dedicated message-mode pipe is
/// one Virtual Pod. The connection's preamble plays the role of the USB descriptor — read, validated with the same
/// <see cref="PodIdentityPolicy"/> as real hardware, and stripped before PodLink ever sees the transport. Compiled only
/// into AURIS_DEBUG_BRIDGE builds (docs/service/10-security.md §10.3): a Release binary contains none of this.
/// </summary>
public sealed class DebugPipePodDiscovery(
    IOptions<AurisOptions> options,
    ILogger<DebugPipePodDiscovery> logger,
    ISettingsManager? settings = null) : IPodDiscoverySource
{
    private static readonly TimeSpan DefaultPreambleTimeout = TimeSpan.FromSeconds(5);

    private TimeSpan PreambleTimeout =>
        settings is null ? DefaultPreambleTimeout : TimeSpan.FromMilliseconds(settings.Current.DebugBridgePreambleTimeoutMs);

    private CancellationTokenSource _stopping = new();
    private readonly Lock _connectionsGate = new();
    private readonly HashSet<Task> _connections = [];
    private Task _acceptLoop = Task.CompletedTask;
    private Task _dataAcceptLoop = Task.CompletedTask;
    private readonly DebugDataPipes _data = new();
    private IPodDiscoverySink? _sink;

    public string Name => "debug-bridge";

    public string PipeName => DebugBridgeProtocol.PipeNameFor(options.Value.Pipe.Name);

    /// <summary>The Data channel's pipe (docs/service/09-debug-bridge.md §9.2): a Virtual Pod connects it before its control pipe.</summary>
    public string DataPipeName => DebugBridgeProtocol.DataPipeNameFor(options.Value.Pipe.Name);

    public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        _sink = sink;
        if (_stopping.IsCancellationRequested)
        {
            _stopping.Dispose();
            _stopping = new CancellationTokenSource(); // a restart after a stop (docs/service/21-pipe-surface-audit.md §21 re-enumerate of a dead source)
        }

        // The first instance is created before returning: a squatted pipe name fails the source's start loudly, and a
        // Virtual Pod connecting from now on is accepted. There is nothing to enumerate — a waiting client simply connects.
        var first = CreateServer(PipeName, firstInstance: true);
        _acceptLoop = Task.Run(() => AcceptLoopAsync(PipeName, first, HandleConnectionAsync, _stopping.Token), CancellationToken.None);
        var firstData = CreateServer(DataPipeName, firstInstance: true);
        _dataAcceptLoop = Task.Run(() => AcceptLoopAsync(DataPipeName, firstData, HandleDataConnectionAsync, _stopping.Token), CancellationToken.None);
        logger.LogWarning("Debug bridge enabled: Virtual Pods may connect on \\\\.\\pipe\\{PipeName}", PipeName);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _acceptLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _dataAcceptLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        Task[] connections;
        lock (_connectionsGate)
        {
            connections = [.. _connections];
        }

        await Task.WhenAll(connections).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _data.ReleaseAll();
        _sink = null;
    }

    private async Task AcceptLoopAsync(
        string name, NamedPipeServerStream server, Func<NamedPipeServerStream, CancellationToken, Task> handle, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                return;
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Debug bridge connection attempt failed");
                await server.DisposeAsync();
                server = CreateServer(name, firstInstance: false);
                continue;
            }

            Track(handle(server, ct));

            try
            {
                server = CreateServer(name, firstInstance: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Debug bridge cannot create another pipe instance; no further Virtual Pods will be accepted");
                return;
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await Task.Yield();
        PodIdentity identity;
        bool withDataPipe;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PreambleTimeout);
            if (await ReadPreambleAsync(pipe, timeout.Token) is not { } decoded)
            {
                logger.LogDebug("Debug bridge connection closed: malformed preamble");
                await pipe.DisposeAsync();
                return;
            }

            (identity, withDataPipe) = decoded;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            logger.LogDebug("Debug bridge connection closed before a preamble arrived");
            await pipe.DisposeAsync();
            return;
        }

        if (!PodIdentityPolicy.IsAurisPod(in identity, out var rejection))
        {
            // docs/service/09-debug-bridge.md §9: identical to an unrelated USB device being plugged in — never surfaced, only a debug note.
            logger.LogDebug("Debug bridge connection closed: {Reason}", rejection);
            await pipe.DisposeAsync();
            return;
        }

        // docs/service/09-debug-bridge.md §9.2: the two pipes are accepted independently, so a data pipe the client connected
        // first may not be held yet. The Pod arrives with it, as a USB Pod arrives with all its endpoints, or the Handshake
        // would find no Data channel and skip the connect-time transfer.
        if (withDataPipe)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PreambleTimeout);
            try
            {
                await _data.WaitForAsync(identity.Serial, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Virtual Pod {Serial} announced a data pipe that never arrived; it connects without a Data channel", identity.Serial);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                return;
            }
        }

        var transport = new DebugPipePodTransport(pipe, options.Value.DebugBridge.HandshakeTimeout, identity.Serial, _data);
        var sink = _sink;
        if (sink is null)
        {
            await transport.DisposeAsync();
            return;
        }

        logger.LogInformation("Virtual Pod {Serial} connected", identity.Serial);
        sink.OnPodArrived(identity.Serial, transport); // ownership of the transport moves to the sink

        // Connection loss is event-driven: a broken pipe fails the pending read or write immediately (docs/service/09-debug-bridge.md §9).
        await transport.Closed;
        logger.LogInformation("Virtual Pod {Serial} disconnected", identity.Serial);
        sink.OnPodDeparted(identity.Serial, transport);
    }

    /// <summary>
    /// A data pipe (docs/service/09-debug-bridge.md §9.2): the same preamble and identity check as the control pipe, then held for its
    /// serial until the control connection's transport uses or releases it. Nothing is read from it here.
    /// </summary>
    private async Task HandleDataConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PreambleTimeout);
            if (await ReadPreambleAsync(pipe, timeout.Token) is ({ } identity, _) && PodIdentityPolicy.IsAurisPod(in identity, out _))
            {
                logger.LogDebug("Virtual Pod {Serial} data pipe connected", identity.Serial);                _data.Attach(identity.Serial, pipe);
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }

        logger.LogDebug("Debug bridge data connection closed: no valid preamble");
        await pipe.DisposeAsync();
    }

    private static async Task<(PodIdentity Identity, bool WithDataPipe)?> ReadPreambleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var buffer = new byte[DebugBridgeProtocol.MaxPreambleSize + 1];
        var read = await pipe.ReadAsync(buffer, ct);
        if (read == 0 || !pipe.IsMessageComplete)
        {
            return null;
        }

        return DebugBridgeProtocol.TryDecodePreamble(buffer.AsSpan(0, read), out var identity, out var withDataPipe) ? (identity, withDataPipe) : null;
    }

    private void Track(Task connection)
    {
        lock (_connectionsGate)
        {
            _connections.Add(connection);
        }

        connection.ContinueWith(
            completed =>
            {
                lock (_connectionsGate)
                {
                    _connections.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static NamedPipeServerStream CreateServer(string name, bool firstInstance) =>
        NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Message, // one write/read is exactly one frame, mirroring USB packet boundaries
            PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            inBufferSize: 4096,
            outBufferSize: 4096,
            BuildSecurity());

    /// <summary>docs/service/10-security.md §10.3: only the account that started the service may connect, and never from the network.</summary>
    private static PipeSecurity BuildSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        using var self = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }
}
#endif
