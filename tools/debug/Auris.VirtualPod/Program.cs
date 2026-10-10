using System.Globalization;
using Auris.Contracts.Protocol;
using Auris.VirtualPod;
using Auris.VirtualPod.Firmware.Board;

// Virtual Pod (docs/service/09-debug-bridge.md §9.2, §9.3).
//   Auris.VirtualPod run --serial <serial> [options]   run one emulated Pod; the console shows its trace and takes commands
//   Auris.VirtualPod ctl <serial> <command...>         one command to a running Virtual Pod; prints its JSON result
if (args.Length >= 2 && args[0].Equals("ctl", StringComparison.OrdinalIgnoreCase))
{
    return await ControlServer.SendAsync(args[1], string.Join(' ', args[2..]), Console.Out);
}

var options = args.Length > 0 && args[0].Equals("run", StringComparison.OrdinalIgnoreCase) ? args[1..] : args;

string? serial = null;
var commandPipe = "Auris.Service.Dev";
var vendorId = PodIdentityPolicy.VendorId;
var productId = PodIdentityPolicy.ProductId;
var firmware = new FirmwareVersion(0, 8, 0);
var build = PodBuildType.DevRelease;
var protocol = ProtocolInfo.Version;
string? flashPath = null;
string? tracePath = null;
var quiet = false;

for (var i = 0; i < options.Length; i++)
{
    var value = i + 1 < options.Length ? options[i + 1] : null;
    var consumed = true;
    switch (options[i].ToLowerInvariant())
    {
        case "--serial" when value is not null:
            serial = value;
            break;
        case "--pipe" when value is not null:
            commandPipe = value;
            break;
        case "--vid" when value is not null && TryParseHex16(value, out var vid):
            vendorId = vid;
            break;
        case "--pid" when value is not null && TryParseHex16(value, out var pid):
            productId = pid;
            break;
        case "--firmware" when value is not null && TryParseVersion(value, out var version):
            firmware = version;
            break;
        case "--build" when value is not null && Enum.TryParse(value, ignoreCase: true, out PodBuildType parsedBuild) && Enum.IsDefined(parsedBuild):
            build = parsedBuild;
            break;
        case "--protocol" when value is not null && ushort.TryParse(value, CultureInfo.InvariantCulture, out var parsedProtocol):
            protocol = parsedProtocol;
            break;
        case "--flash" when value is not null:
            flashPath = value;
            break;
        case "--trace" when value is not null:
            tracePath = value;
            break;
        case "--quiet":
            quiet = true;
            consumed = false;
            break;
        default:
            return Usage($"unrecognized argument '{options[i]}'");
    }

    if (consumed)
    {
        i++;
    }
}

// Required, no default: two instances must never silently share a serial (docs/service/09-debug-bridge.md §9).
if (serial is null)
{
    return Usage("--serial is required");
}

var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auris", "VirtualPod", serial);
flashPath ??= Path.Combine(dataDir, "flash.json");
tracePath ??= Path.Combine(dataDir, "trace.jsonl");

using var trace = new TraceHub(tracePath);
if (!quiet)
{
    trace.Written += e => Console.WriteLine(TraceHub.Format(e));
}

var identity = new PodIdentityInfo(serial, protocol, firmware, build);
await using var device = new VirtualPodDevice(identity, new PodIdentity(vendorId, productId, serial), commandPipe, new JsonFileFlash(flashPath, trace), trace);
var controller = new VirtualPodController(device, trace, flashPath, tracePath);
var server = new ControlServer(serial, controller, device, trace);

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
server.ShutdownRequested += stop.Cancel;

Console.WriteLine($"Virtual Pod '{serial}': firmware {firmware} {build}, protocol {protocol}, debug pipe of '{commandPipe}'.");
Console.WriteLine($"Control: Auris.VirtualPod ctl {serial} <command>   (pipe {ControlServer.PipeNameFor(serial)}; 'help' lists commands)");
Console.WriteLine($"Flash {flashPath}; trace {tracePath}. Ctrl+C stops it.");

device.PowerOn();
var serving = server.RunAsync(stop.Token);
var console = ConsoleLoopAsync(stop.Token);

await Task.WhenAny(serving, console, Task.Delay(Timeout.Infinite, stop.Token));
await stop.CancelAsync();
await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
await device.PowerOffAsync();
return 0;

// Commands typed at the console run like control-pipe commands. End of input leaves the Pod running: started with no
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

        if (line.Trim() is "exit" or "quit")
        {
            return;
        }

        var result = await controller.ExecuteAsync(line, token);
        Console.WriteLine(result.Ok ? result.Result?.ToJsonString(new(Json.Options) { WriteIndented = true }) ?? "ok" : $"!! {result.Error}");
    }
}

static int Usage(string error)
{
    Console.Error.WriteLine($"error: {error}");
    Console.Error.WriteLine("usage: Auris.VirtualPod run --serial <serial> [--pipe <service command pipe, default Auris.Service.Dev>]");
    Console.Error.WriteLine("           [--firmware <a.b.c, default 0.8.0>] [--build <release|devrelease|debug, default devrelease>]");
    Console.Error.WriteLine("           [--protocol <n, default the current one>] [--vid <hex>] [--pid <hex>] [--flash <file>] [--trace <file>] [--quiet]");
    Console.Error.WriteLine("       Auris.VirtualPod ctl <serial> <command...>");
    return 2;
}

static bool TryParseHex16(string text, out ushort value) =>
    ushort.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

static bool TryParseVersion(string text, out FirmwareVersion version)
{
    version = default;
    var parts = text.Split('.');
    if (parts.Length != 3 || !byte.TryParse(parts[0], CultureInfo.InvariantCulture, out var a)
        || !byte.TryParse(parts[1], CultureInfo.InvariantCulture, out var b) || !byte.TryParse(parts[2], CultureInfo.InvariantCulture, out var c))
    {
        return false;
    }

    version = new FirmwareVersion(a, b, c);
    return true;
}
