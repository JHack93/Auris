using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Protocol;

namespace Auris.PodTestBench.Session;

public enum SessionPhase
{
    /// <summary>No transport.</summary>
    Closed,

    /// <summary>A transport is open and no <c>HandshakeRequest</c> has been sent on it.</summary>
    Opened,

    /// <summary><c>HandshakeRequest</c> sent, the Pod's <c>Handshake</c> not yet seen.</summary>
    Requested,

    /// <summary>The Pod answered with the protocol version this bench speaks.</summary>
    Active,

    /// <summary>The Pod answered with another protocol version (docs/service/16-pod-protocol.md §16.2).</summary>
    Incompatible,

    /// <summary>The bench sent <c>HandshakeRejected</c>: the Pod waits, silent, for a fresh <c>HandshakeRequest</c>.</summary>
    Rejected,
}

/// <summary>
/// What the wire says about the session, read from both directions and nothing else. It only observes: deciding what to
/// send is the caller's, or an opt-in helper's. Threadless; the bench feeds it every frame in wire order.
/// </summary>
/// <remarks>
/// A session starts at each <c>HandshakeRequest</c>, as it does for the Pod (docs/pod/02-usb-transport.md §2.7: every
/// handshake request is a session boundary). The Pod's own states it cannot report — Unanswered, a stall verdict — are
/// inferred from what it sends and labelled as inferences.
/// </remarks>
public sealed class SessionTracker
{
    private readonly Dictionary<string, int> _in = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _out = new(StringComparer.Ordinal);

    public SessionPhase Phase { get; private set; } = SessionPhase.Closed;

    public int Sessions { get; private set; }

    public double? HandshakeRequestedAtMs { get; private set; }

    // What the Pod reported in its Handshake.
    public ushort? PodProtocolVersion { get; private set; }

    public string? PodFirmwareVersion { get; private set; }

    public PodBuildType? PodBuildType { get; private set; }

    /// <summary>The Handshake was too short to carry <c>BuildType</c>: protocol 3 or older, read as Release.</summary>
    public bool PodLegacyHandshake { get; private set; }

    public double? HandshakeAtMs { get; private set; }

    /// <summary>Pod frames that arrived in this session before its Handshake (docs/service/16-pod-protocol.md §16.2: at most one orphan is expected).</summary>
    public int PreHandshakeFrames { get; private set; }

    // Brackets (docs/service/16-pod-protocol.md §16.3).
    public bool BracketOpen { get; private set; }

    public int BracketDeltas { get; private set; }

    public double? BracketOpenedAtMs { get; private set; }

    public int Brackets { get; private set; }

    // The Pod's provisional values: what it last asked for.
    public ushort? AskedVolume { get; private set; }

    public byte? AskedMuted { get; private set; }

    // What the bench last confirmed.
    public ushort? SyncedVolume { get; private set; }

    public byte? SyncedMuted { get; private set; }

    public StateSyncFlags? SyncedFlags { get; private set; }

    public double? SyncedAtMs { get; private set; }

    public int ResyncRequests { get; private set; }

    /// <summary>ResyncRequests since the last StateSync the bench sent.</summary>
    public int ResyncRequestsUnanswered { get; private set; }

    public double? LastResyncRequestAtMs { get; private set; }

    public double? EnterLoaderAckAtMs { get; private set; }

    public double? ServiceStoppingSentAtMs { get; private set; }

    /// <summary>
    /// The Pod is controllable as far as the bench can tell: an active session and a confirmed <c>Paired</c> and
    /// <c>AudioAvailable</c> (docs/pod/02-usb-transport.md §2.7, availability gating).
    /// </summary>
    public bool Controllable =>
        Phase == SessionPhase.Active
        && SyncedFlags is { } flags && flags.HasFlag(StateSyncFlags.Paired) && flags.HasFlag(StateSyncFlags.AudioAvailable);

    /// <summary>
    /// Inferred: the Pod asked twice with no answer between, which it does on entering Unanswered (docs/pod/02-usb-transport.md
    /// §2.8: the second request fires on entry). Cleared by the next StateSync.
    /// </summary>
    public bool PodUnansweredInferred => ResyncRequestsUnanswered >= 2;

    public void OnTransportOpened()
    {
        Phase = SessionPhase.Opened;
        ResetSession();
    }

    public void OnTransportClosed()
    {
        Phase = SessionPhase.Closed;
        BracketOpen = false;
    }

    public void Observe(FrameRecord frame)
    {
        Count(frame.Direction == FrameDirection.In ? _in : _out, frame.Name);
        if (frame.Direction == FrameDirection.Out)
        {
            ObserveOut(frame);
        }
        else
        {
            ObserveIn(frame);
        }
    }

    private void ObserveOut(FrameRecord frame)
    {
        switch (frame.Id)
        {
            case ControlMessageId.HandshakeRequest:
                Phase = SessionPhase.Requested;
                Sessions++;
                HandshakeRequestedAtMs = frame.TimeMs;
                ResetSession();
                break;

            case ControlMessageId.HandshakeRejected:
                Phase = SessionPhase.Rejected;
                break;

            case ControlMessageId.StateSync when frame.Decoded.WellFormed:
                SyncedVolume = (ushort)frame.Decoded.Fields["Volume"]!.GetValue<int>();
                SyncedMuted = (byte)frame.Decoded.Fields["Muted"]!.GetValue<int>();
                SyncedFlags = Enum.Parse<StateSyncFlags>(frame.Decoded.Fields["Flags"]!.GetValue<string>().Replace('|', ','));
                SyncedAtMs = frame.TimeMs;
                ResyncRequestsUnanswered = 0;
                break;

            case ControlMessageId.ServiceStopping:
                ServiceStoppingSentAtMs = frame.TimeMs;
                break;
        }
    }

    private void ObserveIn(FrameRecord frame)
    {
        if (frame.Id == ControlMessageId.Handshake)
        {
            ReadHandshake(frame);
            return;
        }

        if (HandshakeAtMs is null)
        {
            PreHandshakeFrames++;
            return;
        }

        switch (frame.Id)
        {
            case ControlMessageId.ChangeStart:
                BracketOpen = true;
                BracketDeltas = 0;
                BracketOpenedAtMs = frame.TimeMs;
                break;

            case ControlMessageId.VolumeChanged when frame.Decoded.WellFormed:
                BracketDeltas++;
                AskedVolume = (ushort)frame.Decoded.Fields["Volume"]!.GetValue<int>();
                break;

            case ControlMessageId.MuteToggled when frame.Decoded.WellFormed:
                BracketDeltas++;
                AskedMuted = (byte)frame.Decoded.Fields["Muted"]!.GetValue<int>();
                break;

            case ControlMessageId.ChangeEnd:
                if (BracketOpen)
                {
                    Brackets++;
                }

                BracketOpen = false;
                break;

            case ControlMessageId.ResyncRequest:
                ResyncRequests++;
                ResyncRequestsUnanswered++;
                LastResyncRequestAtMs = frame.TimeMs;
                break;

            case ControlMessageId.EnterLoaderAck:
                EnterLoaderAckAtMs = frame.TimeMs;
                break;
        }
    }

    private void ReadHandshake(FrameRecord frame)
    {
        HandshakeAtMs = frame.TimeMs;
        var fields = frame.Decoded.Fields;
        PodProtocolVersion = fields["ProtocolVersion"] is { } version ? (ushort)version.GetValue<int>() : null;
        PodFirmwareVersion = fields["FirmwareVersion"]?.GetValue<string>();

        // Read the way Service reads it: a missing or unknown BuildType is Release (docs/service/16-pod-protocol.md §16.2).
        PodLegacyHandshake = !fields.ContainsKey("BuildType");
        PodBuildType = PodBuildTypes.FromWire(frame.Bytes.Length > 6 ? frame.Bytes[6] : null);

        // Only an answer to a request moves the phase; a rejection the bench already sent stands.
        if (Phase is SessionPhase.Requested or SessionPhase.Opened or SessionPhase.Active or SessionPhase.Incompatible)
        {
            Phase = PodProtocolVersion == ProtocolInfo.Version ? SessionPhase.Active : SessionPhase.Incompatible;
        }
    }

    private void ResetSession()
    {
        HandshakeAtMs = null;
        PreHandshakeFrames = 0;
        BracketOpen = false;
        BracketDeltas = 0;
        BracketOpenedAtMs = null;
        AskedVolume = null;
        AskedMuted = null;
        SyncedVolume = null;
        SyncedMuted = null;
        SyncedFlags = null;
        SyncedAtMs = null;
        ResyncRequestsUnanswered = 0;
        EnterLoaderAckAtMs = null;
    }

    private static void Count(Dictionary<string, int> counters, string name) =>
        counters[name] = counters.GetValueOrDefault(name) + 1;

    public JsonObject ToJson()
    {
        var counters = new JsonObject
        {
            ["in"] = new JsonObject(_in.OrderBy(p => p.Key).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
            ["out"] = new JsonObject(_out.OrderBy(p => p.Key).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
        };

        return new JsonObject
        {
            ["phase"] = Phase.ToString(),
            ["sessions"] = Sessions,
            ["handshakeRequestedAt"] = HandshakeRequestedAtMs,
            ["handshakeAt"] = HandshakeAtMs,
            ["preHandshakeFrames"] = PreHandshakeFrames,
            ["pod"] = new JsonObject
            {
                ["protocol"] = (int?)PodProtocolVersion,
                ["firmware"] = PodFirmwareVersion,
                ["build"] = PodBuildType?.ToString(),
                ["legacyHandshake"] = HandshakeAtMs is null ? null : PodLegacyHandshake,
                ["compatible"] = PodProtocolVersion is null ? null : PodProtocolVersion == ProtocolInfo.Version,
            },
            ["controllable"] = Controllable,
            ["bracket"] = new JsonObject
            {
                ["open"] = BracketOpen,
                ["deltas"] = BracketDeltas,
                ["openedAt"] = BracketOpenedAtMs,
                ["count"] = Brackets,
            },
            ["asked"] = new JsonObject { ["volume"] = (int?)AskedVolume, ["muted"] = (int?)AskedMuted },
            ["synced"] = new JsonObject
            {
                ["volume"] = (int?)SyncedVolume,
                ["muted"] = (int?)SyncedMuted,
                ["flags"] = SyncedFlags?.ToString().Replace(", ", "|"),
                ["at"] = SyncedAtMs,
            },
            ["resync"] = new JsonObject
            {
                ["requests"] = ResyncRequests,
                ["unanswered"] = ResyncRequestsUnanswered,
                ["lastAt"] = LastResyncRequestAtMs,
                ["podUnansweredInferred"] = PodUnansweredInferred,
            },
            ["enterLoaderAckAt"] = EnterLoaderAckAtMs,
            ["serviceStoppingSentAt"] = ServiceStoppingSentAtMs,
            ["frames"] = counters,
        };
    }
}
