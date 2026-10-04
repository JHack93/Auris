using Auris.Contracts.Protocol;
using Auris.VirtualPod.Client;

namespace Auris.VirtualPod;

/// <summary>
/// The console form of Virtual Pod (docs/service/09-debug-bridge.md §9): a thin protocol surface, not a Pod emulator. Every
/// outgoing frame is the direct result of a typed command; every inbound frame is printed and never reacted to.
/// </summary>
public sealed class VirtualPodRepl(VirtualPodConnection connection, TextReader input, TextWriter output)
{
    private readonly Lock _outputGate = new();
    private readonly List<string> _sent = [];
    private readonly List<string> _received = [];
    private Task<string?>? _pendingLine;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Print($"Connected as Virtual Pod '{connection.Identity.Serial}' (VID 0x{connection.Identity.VendorId:X4}, PID 0x{connection.Identity.ProductId:X4}). Type 'help'.");
        var printer = PrintInboundAsync();

        while (!connection.Disconnected.IsCompleted)
        {
            var line = await ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break; // end of input
            }

            if (!VirtualPodCommands.TryParse(line, out var command, out var error))
            {
                Print($"!! {error}");
                continue;
            }

            switch (command.Kind)
            {
                case VirtualPodCommandKind.Send:
                    try
                    {
                        await connection.SendRawAsync(command.Frame!, cancellationToken);
                        var description = ControlFrameFormatter.Describe(command.Frame);
                        lock (_outputGate)
                        {
                            _sent.Add(description);
                        }

                        Print($">> {description}");
                    }
                    catch (IOException)
                    {
                        Print("!! not connected");
                    }

                    break;

                case VirtualPodCommandKind.Status:
                    PrintStatus();
                    break;

                case VirtualPodCommandKind.Help:
                    foreach (var (usage, description) in VirtualPodCommands.Catalog)
                    {
                        Print($"  {usage,-50} {description}");
                    }

                    break;

                case VirtualPodCommandKind.Disconnect:
                    await connection.DisposeAsync();
                    break;
            }
        }

        await printer;
        Print("Disconnected.");
    }

    private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        // Console.In's "async" read actually blocks the calling thread, so it runs on its own task and is raced against the
        // connection going away — otherwise a Service that disappears would leave the console waiting for a keystroke.
        _pendingLine ??= Task.Run(() => input.ReadLineAsync(cancellationToken).AsTask(), CancellationToken.None);
        if (await Task.WhenAny(_pendingLine, connection.Disconnected) != _pendingLine)
        {
            return null;
        }

        var line = await _pendingLine;
        _pendingLine = null;
        return line;
    }

    private async Task PrintInboundAsync()
    {
        await foreach (var frame in connection.Frames.ReadAllAsync())
        {
            var description = frame.ToString();
            lock (_outputGate)
            {
                _received.Add(description);
            }

            Print($"<< {description}");
        }
    }

    private void PrintStatus()
    {
        lock (_outputGate)
        {
            output.WriteLine($"  sent {_sent.Count} frame(s), received {_received.Count} frame(s)");
            WriteLast("last sent", _sent);
            WriteLast($"last {ControlMessageId.StateSync}", _received.Where(r => r.StartsWith(nameof(ControlMessageId.StateSync), StringComparison.Ordinal)).ToList());
            WriteLast($"last {ControlMessageId.AudioName}", _received.Where(r => r.StartsWith(nameof(ControlMessageId.AudioName), StringComparison.Ordinal)).ToList());
        }

        void WriteLast(string label, List<string> items) => output.WriteLine($"  {label}: {(items.Count > 0 ? items[^1] : "-")}");
    }

    private void Print(string line)
    {
        lock (_outputGate)
        {
            output.WriteLine(line);
        }
    }
}
