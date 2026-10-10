using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Transport;

/// <summary>
/// Hosts the debug bridge's pipe the way Auris Service does (docs/service/09-debug-bridge.md §9), so a Virtual Pod
/// connects to the bench instead: start Virtual Pod with <c>--pipe &lt;baseName&gt;</c>. Each connection, after its
/// preamble, is one <see cref="DebugPipeTransport"/>. That gives the SDK and the suite a Pod with no hardware, and lets
/// the bench and Virtual Pod check each other.
/// </summary>
public sealed class DebugPipeHost(string baseName) : IAsyncDisposable
{
    private static readonly TimeSpan PreambleTimeout = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _stopping = new();

    public string BaseName { get; } = baseName;

    /// <summary>The pipe a Virtual Pod started with <c>--pipe BaseName</c> connects to.</summary>
    public string PipeName => DebugBridgeProtocol.PipeNameFor(BaseName);

    /// <summary>Waits for the next Virtual Pod to connect and introduce itself.</summary>
    public async Task<DebugPipeTransport> AcceptAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
        while (true)
        {
            var pipe = Create();
            try
            {
                await pipe.WaitForConnectionAsync(linked.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                timeout.CancelAfter(PreambleTimeout);
                var buffer = new byte[DebugBridgeProtocol.MaxPreambleSize + 1];
                var read = await pipe.ReadAsync(buffer, timeout.Token);
                if (read > 0 && pipe.IsMessageComplete && DebugBridgeProtocol.TryDecodePreamble(buffer.AsSpan(0, read), out var identity))
                {
                    return new DebugPipeTransport(pipe, PipeName, identity);
                }
            }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !linked.IsCancellationRequested))
            {
                // A client that broke off or never introduced itself: wait for the next one.
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }

            await pipe.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _stopping.Dispose();
    }

    // Message mode: one write is one transfer, as USB keeps packet boundaries. No buffer quota, so a write waits for a
    // read, as an IN transfer waits for the host's IN token: that is what makes stopping reads stall the Pod.
    private NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        using var self = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Message, PipeOptions.Asynchronous, 0, 0, security);
    }
}

/// <summary>
/// One Virtual Pod on the debug pipe. It carries the Control channel only: the pipe has no endpoint 0, no Bulk pair
/// and no pipe reset, and those operations say so rather than pretend.
/// </summary>
public sealed class DebugPipeTransport : IBenchTransport
{
    private const byte PipeOut = 0x01;
    private const byte PipeIn = 0x81;

    private readonly NamedPipeServerStream _pipe;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    internal DebugPipeTransport(NamedPipeServerStream pipe, string pipeName, PodIdentity identity)
    {
        _pipe = pipe;
        Path = $@"\\.\pipe\{pipeName}";
        Identity = identity;
    }

    public string Kind => "debug-pipe";

    public string Path { get; }

    public PodIdentity Identity { get; }

    public IReadOnlyList<PipeInfo> Pipes { get; } =
    [
        new(PipeOut, PipeType.Interrupt, ProtocolInfo.MaxFrameSize, 1),
        new(PipeIn, PipeType.Interrupt, ProtocolInfo.MaxFrameSize, 1),
    ];

    public byte ControlIn => PipeIn;

    public byte ControlOut => PipeOut;

    /// <summary>The pipe is created with no buffer quota, so a Virtual Pod's write completes only when the bench reads it: not reading stalls it as USB does (checked by <c>VirtualPodLoopbackTests</c>).</summary>
    public TransportCapabilities Capabilities => TransportCapabilities.ReadStallsDevice;

    public Task Closed => _closed.Task;

    public string? ClosedReason => _closed.Task.IsCompleted ? "the Virtual Pod disconnected" : null;

    public async ValueTask<int> ReadAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        RequirePipe(pipe, PipeIn);
        try
        {
            while (true)
            {
                var read = await _pipe.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    if (!_pipe.IsConnected)
                    {
                        _closed.TrySetResult();
                        return 0;
                    }

                    continue;
                }

                // Longer than the buffer: what an endpoint would have truncated. The rest is discarded.
                var scratch = new byte[ProtocolInfo.MaxFrameSize];
                while (!_pipe.IsMessageComplete && await _pipe.ReadAsync(scratch, cancellationToken) > 0)
                {
                }

                return read;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _closed.TrySetResult();
            return 0;
        }
    }

    public async ValueTask WriteAsync(byte pipe, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        RequirePipe(pipe, PipeOut);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await _pipe.WriteAsync(data, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _closed.TrySetResult();
            throw new TransportClosedException($"the Virtual Pod disconnected ({ex.Message})");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public ValueTask<int> ControlTransferAsync(UsbSetupPacket setup, Memory<byte> data, CancellationToken cancellationToken) =>
        throw new BenchException("control transfers are not available on the debug-pipe transport: it has no endpoint 0");

    public ValueTask ResetPipeAsync(byte pipe) => throw new BenchException("pipe reset is not available on the debug-pipe transport");

    public ValueTask AbortPipeAsync(byte pipe) => throw new BenchException("pipe abort is not available on the debug-pipe transport");

    public async ValueTask DisposeAsync()
    {
        await _pipe.DisposeAsync();
        _closed.TrySetResult();
    }

    private static void RequirePipe(byte pipe, byte expected)
    {
        if (pipe != expected)
        {
            throw new BenchException($"pipe 0x{pipe:X2} does not exist on the debug-pipe transport (Control channel only: 0x01 OUT, 0x81 IN)");
        }
    }
}
