using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Auris.VirtualPod.Firmware;

namespace Auris.VirtualPod;

/// <summary>
/// The control pipe (docs/service/09-debug-bridge.md §9.3): <c>\\.\pipe\Auris.VirtualPod.&lt;serial&gt;</c>, current user only.
/// One command line in, one JSON line out (<c>{"ok":true,"result":…}</c> or <c>{"ok":false,"error":"…"}</c>), as many as
/// the client likes on one connection. <c>watch</c> turns the connection into a stream of trace entries and screen
/// models until the client closes it — what a GUI subscribes to.
/// </summary>
public sealed class ControlServer(string serial, VirtualPodController controller, VirtualPodDevice device, TraceHub trace)
{
    public const string PipePrefix = "Auris.VirtualPod.";

    public static string PipeNameFor(string serial) => PipePrefix + serial;

    /// <summary>Raised when a client sends <c>shutdown</c>.</summary>
    public event Action? ShutdownRequested;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
        while (!cancellationToken.IsCancellationRequested)
        {
            var pipe = Create();
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                break;
            }

            clients.RemoveAll(c => c.IsCompleted);
            clients.Add(ServeAsync(pipe, cancellationToken));
        }

        await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            PipeNameFor(serial), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            try
            {
                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    var command = line.Trim();
                    if (command.Equals("watch", StringComparison.OrdinalIgnoreCase))
                    {
                        await WatchAsync(pipe, writer, cancellationToken);
                        return;
                    }

                    if (command.Equals("shutdown", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync(Serialize(CommandResult.Success()));
                        ShutdownRequested?.Invoke();
                        return;
                    }

                    var result = await controller.ExecuteAsync(command, cancellationToken);
                    await writer.WriteLineAsync(Serialize(result));
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task WatchAsync(NamedPipeServerStream pipe, StreamWriter writer, CancellationToken cancellationToken)
    {
        var events = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
        object? lastScreen = null;

        void OnTrace(TraceEntry e) => events.Writer.TryWrite(new JsonObject { ["event"] = "trace", ["entry"] = Snapshot.Node(e) });
        void OnChanged()
        {
            var screen = device.Firmware?.ScreenMailbox.Read();
            if (screen is not null && !ReferenceEquals(screen, Interlocked.Exchange(ref lastScreen, screen)))
            {
                events.Writer.TryWrite(new JsonObject { ["event"] = "screen", ["screen"] = Snapshot.Node(screen) });
            }
        }

        using var closed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        trace.Written += OnTrace;
        device.Changed += OnChanged;
        try
        {
            OnChanged();
            // The client only ever closes a watch: a read completing, with anything, ends it.
            _ = pipe.ReadAsync(new byte[1], closed.Token).AsTask().ContinueWith(_ => closed.Cancel(), TaskScheduler.Default);
            await foreach (var message in events.Reader.ReadAllAsync(closed.Token))
            {
                await writer.WriteLineAsync(message.ToJsonString(Json.Options));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            trace.Written -= OnTrace;
            device.Changed -= OnChanged;
        }
    }

    public static string Serialize(CommandResult result) =>
        (result.Ok
            ? new JsonObject { ["ok"] = true, ["result"] = result.Result?.DeepClone() }
            : new JsonObject { ["ok"] = false, ["error"] = result.Error }).ToJsonString(Json.Options);

    /// <summary>The client side: one command to a running Virtual Pod, its JSON line back.</summary>
    public static async Task<int> SendAsync(string serial, string command, TextWriter output)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeNameFor(serial), PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(3000);
        }
        catch (TimeoutException)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = $"no Virtual Pod '{serial}' is running" }));
            return 1;
        }

        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        var reader = new StreamReader(pipe, new UTF8Encoding(false));
        await writer.WriteLineAsync(command);

        if (command.Trim().Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        }

        var response = await reader.ReadLineAsync();
        if (response is null)
        {
            return 1;
        }

        await output.WriteLineAsync(response);
        return JsonNode.Parse(response)?["ok"]?.GetValue<bool>() == true ? 0 : 1;
    }
}
