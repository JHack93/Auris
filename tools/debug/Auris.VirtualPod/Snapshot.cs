using System.Text.Json;
using System.Text.Json.Nodes;

namespace Auris.VirtualPod;

/// <summary>Everything observable about a Virtual Pod, as one JSON document — what <c>state</c> returns and <c>wait</c> matches against.</summary>
internal static class Snapshot
{
    /// <summary>Short names for the paths a test usually waits on.</summary>
    public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["view"] = "screen.view",
        ["volume"] = "screen.volumePercent",
        ["muted"] = "screen.muted",
        ["panel"] = "screen.panel",
        ["page"] = "screen.page",
        ["link"] = "mirror.linkState",
        ["sync"] = "mirror.syncState",
        ["controllable"] = "mirror.controllable",
        ["flags"] = "mirror.flags",
        ["power"] = "bus.power",
        ["connected"] = "bus.serviceConnected",
        ["bracket"] = "diag.bracketOpen",
        ["resync"] = "diag.resyncPhase",
        ["pending"] = "diag.txPending",
    };

    public static JsonObject Take(VirtualPodDevice device, string? flashPath, string? tracePath)
    {
        var firmware = device.Firmware;
        var root = new JsonObject
        {
            ["identity"] = new JsonObject
            {
                ["serial"] = device.Identity.Serial,
                ["firmware"] = device.Identity.FirmwareVersion.ToString(),
                ["build"] = device.Identity.BuildType.ToString(),
                ["protocol"] = device.Identity.ProtocolVersion,
            },
            ["bus"] = Node(device.Bus),
            ["mirror"] = firmware is null ? null : Node(firmware.RenderMailbox.Read()),
            ["diag"] = firmware is null ? null : Node(firmware.DiagMailbox.Read()),
            ["screen"] = firmware is null ? null : Node(firmware.ScreenMailbox.Read()),
            ["settings"] = firmware is null ? null : Node(firmware.Settings.Values),
            ["tunables"] = firmware is null ? null : Tunables(firmware),
            ["files"] = new JsonObject { ["flash"] = flashPath, ["trace"] = tracePath },
        };
        return root;
    }

    public static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Json.Options);

    /// <summary>The adopted table by contract name (Core 0's), and the input set Core 1 runs on, which lags it by a tick.</summary>
    private static JsonObject Tunables(Firmware.PodFirmware firmware)
    {
        var adopted = new JsonObject();
        foreach (var d in Contracts.Protocol.TunableCatalog.All)
        {
            adopted[d.Name] = firmware.TunableSet.Adopted[d.Key];
        }

        return new JsonObject
        {
            ["adopted"] = adopted,
            ["input"] = Node(firmware.Core1.Input.Current),
        };
    }

    /// <summary>Flattens to <c>a.b.c → text</c>, the shape <c>wait</c> conditions are written in.</summary>
    public static Dictionary<string, string> Flatten(JsonNode? node)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Walk(node, "", result);
        return result;
    }

    private static void Walk(JsonNode? node, string path, Dictionary<string, string> into)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj)
                {
                    Walk(child, path.Length == 0 ? key : $"{path}.{key}", into);
                }

                break;
            case JsonArray array:
                into[path] = string.Join(",", array.Select(a => a?.ToString()));
                break;
            case null:
                into[path] = "null";
                break;
            default:
                into[path] = node.ToString();
                break;
        }
    }

    public static string Resolve(string key) => Aliases.TryGetValue(key, out var path) ? path : key;
}
