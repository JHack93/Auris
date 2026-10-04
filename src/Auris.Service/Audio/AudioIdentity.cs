using Auris.Contracts.Pipe;

namespace Auris.Service.Audio;

/// <summary>
/// Everything known about an endpoint's identity, observed live or taken from the persisted snapshot (docs/service/17-audio-endpoint-identity.md §17.1). Only
/// non-editable facts take part in recognition; <see cref="FriendlyName"/> and <see cref="EndpointName"/> are kept for
/// display, since a user can rename an endpoint at any time.
/// </summary>
public readonly record struct AudioIdentitySnapshot(
    string FriendlyName,
    AudioFlow Flow,
    string? HardwareInstanceId,
    Guid? ContainerId,
    string? EndpointName = null,
    string? AdapterName = null,
    AudioEndpointSlot? Slot = null,
    uint? FormFactor = null)
{
    public static AudioIdentitySnapshot From(AudioEndpointInfo info) =>
        new(info.FriendlyName, info.Flow, info.HardwareInstanceId, info.ContainerId, info.EndpointName, info.AdapterName, info.Slot, info.FormFactor);
}

/// <summary>
/// The tiers of the match cascade (docs/service/17-audio-endpoint-identity.md §17.2), in the order they are tried. Every key includes
/// Flow. The first five also include the endpoint's slot inside its device, so sibling endpoints never share a key; they
/// differ in how the device is recognized. The last three stand in for the slot with the form factor, for when a driver
/// change renumbered the device's filters and pins.
/// </summary>
public enum AudioMatchTier
{
    /// <summary>The same unit, wherever it is plugged: a genuine device serial.</summary>
    HardwareSerial,

    /// <summary>The same unit: a Container ID that distinguishes a device.</summary>
    ContainerId,

    /// <summary>The same unit in the same place: the full hardware instance ID, port-derived when there is no serial.</summary>
    Location,

    /// <summary>The same model, another unit or another port: the hardware ID without its instance segment (a replacement).</summary>
    Model,

    /// <summary>The same product when the hardware node is unknown: the adapter name.</summary>
    AdapterName,

    HardwareSerialByFormFactor,

    ContainerIdByFormFactor,

    LocationByFormFactor,
}

/// <summary>The per-tier keys of docs/service/17-audio-endpoint-identity.md §17.2 and the heuristics deciding whether a raw value is usable at all (docs/service/17-audio-endpoint-identity.md §17.3).</summary>
public static class AudioIdentityKeys
{
    /// <summary>
    /// Container ID Windows gives every device integrated into the PC (onboard audio, a monitor's HDMI audio, …). Shared
    /// by all of them, so it identifies nothing.
    /// </summary>
    public static readonly Guid SystemContainerId = new("00000000-0000-0000-ffff-ffffffffffff");

    public static readonly IReadOnlyList<AudioMatchTier> Tiers = Enum.GetValues<AudioMatchTier>();

    /// <summary>
    /// The hardware device instance ID, when its trailing segment is a genuine device serial rather than a
    /// Windows-synthesized, topology-derived placeholder (<c>6&amp;2ee9cfa9&amp;0&amp;0001</c>). The whole instance ID is
    /// the key, not the serial alone, so the vendor/product prefix takes part in the comparison. Null when unusable.
    /// </summary>
    public static string? HardwareSerial(string? hardwareInstanceId)
    {
        if (Location(hardwareInstanceId) is not { } location)
        {
            return null;
        }

        // A synthesized instance segment always joins its fields with '&'; Windows never uses a serial containing one.
        return location[(location.LastIndexOf('\\') + 1)..].Contains('&') ? null : location;
    }

    /// <summary>The full hardware instance ID, genuine or synthesized. Null when not a well-formed instance ID.</summary>
    public static string? Location(string? hardwareInstanceId)
    {
        if (string.IsNullOrWhiteSpace(hardwareInstanceId))
        {
            return null;
        }

        var parts = hardwareInstanceId.Split('\\');
        return parts.Length >= 3 && !parts.Any(string.IsNullOrEmpty) ? hardwareInstanceId.ToUpperInvariant() : null;
    }

    /// <summary>The hardware instance ID without its instance segment (<c>USB\VID_046D&amp;PID_0A89</c>): the product model.</summary>
    public static string? Model(string? hardwareInstanceId) =>
        Location(hardwareInstanceId) is { } location ? location[..location.LastIndexOf('\\')] : null;

    /// <summary>A Container ID that actually distinguishes a device. Null when unusable.</summary>
    public static Guid? Container(Guid? containerId) =>
        containerId is { } id && id != Guid.Empty && id != SystemContainerId ? id : null;

    public static string? Adapter(string? adapterName) => string.IsNullOrWhiteSpace(adapterName) ? null : adapterName.Trim();

    /// <summary>The comparable key of one tier. Null when the snapshot cannot supply every part of it.</summary>
    public static object? For(AudioMatchTier tier, AudioIdentitySnapshot identity)
    {
        var slot = identity.Slot is { } s ? s.ToString() : null;
        var formFactor = identity.FormFactor;
        var device = tier switch
        {
            AudioMatchTier.HardwareSerial or AudioMatchTier.HardwareSerialByFormFactor => (object?)HardwareSerial(identity.HardwareInstanceId),
            AudioMatchTier.ContainerId or AudioMatchTier.ContainerIdByFormFactor => Container(identity.ContainerId),
            AudioMatchTier.Location or AudioMatchTier.LocationByFormFactor => Location(identity.HardwareInstanceId),
            AudioMatchTier.Model => Model(identity.HardwareInstanceId),
            AudioMatchTier.AdapterName => Adapter(identity.AdapterName),
            _ => throw new ArgumentOutOfRangeException(nameof(tier)),
        };

        if (device is null)
        {
            return null;
        }

        return tier >= AudioMatchTier.HardwareSerialByFormFactor
            ? formFactor is { } f ? (tier, device, f, identity.Flow) : null
            : slot is not null ? (tier, device, slot, identity.Flow) : null;
    }
}

/// <summary>Which node of an endpoint's PnP ancestry is the hardware device carrying the serial (docs/service/17-audio-endpoint-identity.md §17.3).</summary>
public static class AudioHardwareLineage
{
    /// <summary>
    /// Picks the nearest ancestor that is not a USB interface function (<c>USB\VID_x&amp;PID_y&amp;MI_nn\…</c>). For a
    /// composite USB device the endpoint's parent is such an interface, whose instance segment is always synthesized; the
    /// serial lives one level up, on the device itself. Non-USB parents (HD Audio, Bluetooth) are returned as they are —
    /// deciding whether their trailing segment is a serial is <see cref="AudioIdentityKeys.HardwareSerial"/>'s job.
    /// </summary>
    /// <param name="ancestors">Device instance IDs, nearest first, starting with the endpoint's parent.</param>
    public static string? SelectHardwareInstance(IEnumerable<string> ancestors)
    {
        foreach (var instanceId in ancestors)
        {
            if (!IsUsbInterfaceFunction(instanceId))
            {
                return instanceId;
            }
        }

        return null;
    }

    public static bool IsUsbInterfaceFunction(string instanceId)
    {
        var parts = instanceId.Split('\\');
        return parts.Length >= 2 && parts[1].Contains("&MI_", StringComparison.OrdinalIgnoreCase);
    }
}

public readonly record struct AudioMatch<TEndpoint, TCandidate>(TEndpoint Endpoint, TCandidate Candidate, AudioMatchTier Tier);

/// <summary>
/// The match cascade of docs/service/17-audio-endpoint-identity.md §17.2 as a pure function over every unresolved endpoint at once.
/// Tier by tier, an endpoint and a candidate are matched only when each is the <em>only</em> one on its side with that
/// key — two present endpoints that could claim the same entity, or two entities one endpoint could be, are ambiguous and
/// wait for a weaker tier or stay unmatched; nothing is ever guessed. Matches made at a tier leave the pool before the
/// next tier, so a strong match can resolve what would otherwise be ambiguous further down. The result does not depend on
/// the order endpoints were discovered in.
/// </summary>
public static class AudioIdentityMatcher
{
    /// <param name="endpoints">Present endpoints not bound to a persisted entity: the only possible claimants.</param>
    /// <param name="candidates">Persisted entities not bound to any present endpoint.</param>
    public static IReadOnlyList<AudioMatch<TEndpoint, TCandidate>> Resolve<TEndpoint, TCandidate>(
        IEnumerable<(TEndpoint Item, AudioIdentitySnapshot Identity)> endpoints,
        IEnumerable<(TCandidate Item, AudioIdentitySnapshot Identity)> candidates)
    {
        var openEndpoints = endpoints.ToList();
        var openCandidates = candidates.ToList();
        var matches = new List<AudioMatch<TEndpoint, TCandidate>>();

        foreach (var tier in AudioIdentityKeys.Tiers)
        {
            if (openEndpoints.Count == 0 || openCandidates.Count == 0)
            {
                break;
            }

            var candidatesByKey = openCandidates
                .Select((c, index) => (Key: AudioIdentityKeys.For(tier, c.Identity), Index: index))
                .Where(c => c.Key is not null)
                .GroupBy(c => c.Key!)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single().Index);

            var tierMatches = openEndpoints
                .Select((e, index) => (Key: AudioIdentityKeys.For(tier, e.Identity), Index: index))
                .Where(e => e.Key is not null)
                .GroupBy(e => e.Key!)
                .Where(g => g.Count() == 1 && candidatesByKey.ContainsKey(g.Key))
                .Select(g => (Endpoint: g.Single().Index, Candidate: candidatesByKey[g.Key]))
                .ToArray();

            foreach (var (endpoint, candidate) in tierMatches)
            {
                matches.Add(new AudioMatch<TEndpoint, TCandidate>(openEndpoints[endpoint].Item, openCandidates[candidate].Item, tier));
            }

            foreach (var index in tierMatches.Select(m => m.Endpoint).OrderDescending())
            {
                openEndpoints.RemoveAt(index);
            }

            foreach (var index in tierMatches.Select(m => m.Candidate).OrderDescending())
            {
                openCandidates.RemoveAt(index);
            }
        }

        return matches;
    }
}
