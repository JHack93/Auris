using System.Globalization;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;
using Auris.VirtualPod;
using Auris.VirtualPod.Client;

// Virtual Pod console (docs/service/09-debug-bridge.md §9.1).
//   Auris.VirtualPod --serial <serial> [--pipe <service command pipe>] [--vid <hex>] [--pid <hex>]
string? serial = null;
var commandPipe = "Auris.Service.Dev";
var vendorId = PodIdentityPolicy.VendorId;
var productId = PodIdentityPolicy.ProductId;

for (var i = 0; i < args.Length; i++)
{
    var value = i + 1 < args.Length ? args[i + 1] : null;
    switch (args[i].ToLowerInvariant())
    {
        case "--serial" when value is not null:
            serial = value;
            i++;
            break;
        case "--pipe" when value is not null:
            commandPipe = value;
            i++;
            break;
        case "--vid" when value is not null && TryParseHex16(value, out var vid):
            vendorId = vid;
            i++;
            break;
        case "--pid" when value is not null && TryParseHex16(value, out var pid):
            productId = pid;
            i++;
            break;
        default:
            return Usage($"unrecognized argument '{args[i]}'");
    }
}

// Required, no default: two instances must never silently share a serial (docs/service/09-debug-bridge.md §9).
if (serial is null)
{
    return Usage("--serial is required");
}

VirtualPodConnection connection;
try
{
    connection = await VirtualPodConnection.ConnectAsync(commandPipe, new PodIdentity(vendorId, productId, serial));
}
catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Cannot connect to \\\\.\\pipe\\{DebugBridgeProtocol.PipeNameFor(commandPipe)}: {ex.Message}");
    Console.Error.WriteLine("Is Auris Service running as a debug-bridge build with Auris:DebugBridge:Enabled = true?");
    return 1;
}

await using (connection)
{
    await new VirtualPodRepl(connection, Console.In, Console.Out).RunAsync();
}

return 0;

static int Usage(string error)
{
    Console.Error.WriteLine($"error: {error}");
    Console.Error.WriteLine("usage: Auris.VirtualPod --serial <serial> [--pipe <service command pipe, default Auris.Service.Dev>] [--vid <hex>] [--pid <hex>]");
    return 2;
}

static bool TryParseHex16(string text, out ushort value) =>
    ushort.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
