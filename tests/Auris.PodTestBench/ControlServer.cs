using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Auris.PodTestBench.Tracing;

namespace Auris.PodTestBench.Host;

/// <summary>
/// The control pipe <c>\\.\pipe\Auris.PodTestBench.&lt;name&gt;</c>, current user only — the same shape as Virtual
/// Pod's (docs/service/09-debug-bridge.md §9.3), so one habit drives both: one command line in, one JSON line out, any
/// number per connection; <c>watch</c> turns the connection into a stream of trace entries until the client closes it;
/// <c>shutdown</c> stops the bench gracefully.
/// </summary>
public sealed class ControlServer(string name, BenchController controller, BenchTrace trace)
{
    public const string PipePrefix = "Auris.PodTestBench.";

    public static string PipeNameFor(string name) => PipePrefix + name;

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
        using var self = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            PipeNameFor(name), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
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
                    var command = line.Trim().TrimStart('﻿');
                    if (command.Equals("watch", StringComparison.OrdinalIgnoreCase))
                    {
                        await WatchAsync(pipe, writer, cancellationToken);
                        return;
                    }

                    if (command.Equals("shutdown", StringComparison.OrdinalIgnoreCase) || command.Equals("exit", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync(CommandResult.Success("stopping").ToJsonLine());
                        ShutdownRequested?.Invoke();
                        return;
                    }

                    var result = await controller.ExecuteAsync(command, cancellationToken);
                    await writer.WriteLineAsync(result.ToJsonLine());
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task WatchAsync(NamedPipeServerStream pipe, StreamWriter writer, CancellationToken cancellationToken)
    {
        var events = Channel.CreateUnbounded<TraceEntry>(new UnboundedChannelOptions { SingleReader = true });
        void OnTrace(TraceEntry e) => events.Writer.TryWrite(e);

        using var closed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        trace.Written += OnTrace;
        try
        {
            // The client only ever closes a watch: a read completing, with anything, ends it.
            _ = pipe.ReadAsync(new byte[1], closed.Token).AsTask().ContinueWith(_ => closed.Cancel(), TaskScheduler.Default);
            await foreach (var entry in events.Reader.ReadAllAsync(closed.Token))
            {
                var line = new JsonObject { ["event"] = "trace", ["entry"] = JsonSerializer.SerializeToNode(entry, Json.Options) };
                await writer.WriteLineAsync(line.ToJsonString(Json.Options));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            trace.Written -= OnTrace;
        }
    }

    /// <summary>The client side: one command to a running bench, its JSON line back; non-zero exit on failure.</summary>
    public static async Task<int> SendAsync(string name, string command, TextWriter output)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeNameFor(name), PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(3000);
        }
        catch (TimeoutException)
        {
            await output.WriteLineAsync(CommandResult.Failure($"no bench named '{name}' is running (pipe {PipeNameFor(name)})").ToJsonLine());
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
