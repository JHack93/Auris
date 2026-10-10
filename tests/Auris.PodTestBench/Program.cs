using Auris.PodTestBench;
using Auris.PodTestBench.Devices;
using Auris.PodTestBench.Loader;
using Auris.PodTestBench.Host;
using Auris.PodTestBench.Service;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;

// The Pod test bench (tests/Auris.PodTestBench/README.md):
//   Auris.PodTestBench run [--serial S] [--pipe [base]] [--name N] [--raw] [--trace file] [--quiet]
//   Auris.PodTestBench ctl <name> <command…>      one command to a running bench; prints its JSON result
if (args.Length >= 2 && args[0].Equals("ctl", StringComparison.OrdinalIgnoreCase))
{
    return await ControlServer.SendAsync(args[1], CommandLine.Join(args[2..]), Console.Out);
}

var options = args.Length > 0 && args[0].Equals("run", StringComparison.OrdinalIgnoreCase) ? args[1..] : args;

string? serial = null;
string? pipeBase = null;
string? name = null;
string? tracePath = null;
var raw = false;
var quiet = false;
for (var i = 0; i < options.Length; i++)
{
    var value = i + 1 < options.Length && !options[i + 1].StartsWith("--", StringComparison.Ordinal) ? options[i + 1] : null;
    switch (options[i].ToLowerInvariant())
    {
        case "--serial" when value is not null:
            serial = value;
            i++;
            break;
        case "--pipe":
            pipeBase = value ?? "Auris.PodTestBench";
            i += value is null ? 0 : 1;
            break;
        case "--name" when value is not null:
            name = value;
            i++;
            break;
        case "--trace" when value is not null:
            tracePath = value;
            i++;
            break;
        case "--raw":
            raw = true;
            break;
        case "--quiet":
            quiet = true;
            break;
        default:
            Console.Error.WriteLine($"error: unrecognized argument '{options[i]}'");
            Console.Error.WriteLine("usage: Auris.PodTestBench run [--serial <serial>] [--pipe [<base, default Auris.PodTestBench>]] [--name <control name>]");
            Console.Error.WriteLine("           [--raw] [--trace <file>] [--quiet]");
            Console.Error.WriteLine("       Auris.PodTestBench ctl <name> <command…>");
            return 2;
    }
}

name ??= serial ?? "bench";
tracePath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auris", "PodTestBench", name, "trace.jsonl");

using var trace = new BenchTrace(TimeProvider.System);
trace.AttachFile(tracePath);
var consoleGate = new Lock();
if (!quiet)
{
    trace.Written += e =>
    {
        lock (consoleGate)
        {
            Console.WriteLine(BenchTrace.Format(e));
        }
    };
}

await using var bench = new PodBench(TimeProvider.System, trace);
using var service = new ServiceHelper(bench);
if (!raw)
{
    // A Service-like session by default; --raw leaves every decision to the caller.
    service.EnableAll();
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

DeviceWatcher? watcher = null;
PodFollower? follower = null;
Task sourceLoop = Task.CompletedTask;
await using var pipeHost = pipeBase is null ? null : new DebugPipeHost(pipeBase);
if (pipeHost is not null)
{
    // Virtual Pods connect by themselves; each one replaces the last, as a re-plugged cable would.
    sourceLoop = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var transport = await pipeHost.AcceptAsync(stop.Token);
                await bench.AttachAsync(transport);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    });
}
else
{
    // Every Pod by serial through every state, and the followed one opened whenever it runs.
    watcher = new DeviceWatcher(trace, bench);
    follower = new PodFollower(bench, watcher, serial);
}

using var watcherScope = watcher;
using var followerScope = follower;
var controller = new BenchController(bench, service, watcher, follower, new LoaderClient(trace));
var server = new ControlServer(name, controller, trace);
server.ShutdownRequested += stop.Cancel;

Console.WriteLine(pipeHost is null
    ? $"Pod test bench '{name}' on USB{(serial is null ? "" : $", Pod {serial}")}{(raw ? ", raw" : ", Service-like")}."
    : $"Pod test bench '{name}' hosting the debug pipe \\\\.\\pipe\\{pipeHost.PipeName}: start Virtual Pod with --pipe {pipeBase}{(raw ? "; raw" : "; Service-like")}.");
Console.WriteLine($"Control: Auris.PodTestBench ctl {name} <command>   (pipe {ControlServer.PipeNameFor(name)}; 'help' lists commands)");
Console.WriteLine($"Trace {tracePath}. Ctrl+C stops it.");

// Starting lists what is present; the follower opens a running Pod from that alone.
watcher?.Start();

var serving = server.RunAsync(stop.Token);
var console = ConsoleLoopAsync(stop.Token);
await Task.WhenAny(serving, console, Task.Delay(Timeout.Infinite, stop.Token)); // WhenAny never throws
await stop.CancelAsync();
await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
await sourceLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
await bench.DetachAsync("the bench stopped");
return 0;

// Commands typed at the console run like control-pipe commands. End of input leaves the bench running: started with no
// console attached, it is driven through the control pipe instead.
async Task ConsoleLoopAsync(CancellationToken token)
{
    while (!token.IsCancellationRequested)
    {
        var line = await Task.Run(Console.In.ReadLine, CancellationToken.None).WaitAsync(token);
        if (line is null)
        {
            await Task.Delay(Timeout.Infinite, token);
            return;
        }

        if (line.Trim().TrimStart('﻿') is "exit" or "quit" or "shutdown")
        {
            return;
        }

        var result = await controller.ExecuteAsync(line, token);
        lock (consoleGate)
        {
            Console.WriteLine(result.Ok
                ? result.Result is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var text) ? text : result.Result?.ToJsonString(Json.Indented) ?? "ok"
                : $"!! {result.Error}");
        }
    }
}
