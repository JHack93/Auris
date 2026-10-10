using Auris.Contracts.Pipe;

namespace Auris.Service.Hosting;

/// <summary>
/// Static deployment configuration bound from appsettings.json section <c>Auris</c>.
/// Distinct from runtime-changeable service settings owned by Settings Manager (docs/service/03-macro-architecture.md §3.8).
/// </summary>
public sealed class AurisOptions
{
    public const string SectionName = "Auris";

    /// <summary>Overrides <c>%ProgramData%\Auris</c> (root CLAUDE.md §4.4). Intended for tests and development only.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>
    /// How long the host waits for every hosted service to stop (docs/service/08-shutdown.md §8). Deployment configuration rather than a runtime
    /// setting because the host reads it before <c>settings.json</c> is loaded. At least the sum of the SCM phase hints
    /// (<see cref="ShutdownPhaseHints"/>, 17 s by default) so the worst case is never cut short; raised from 15 s on
    /// 2026-09-24 when that gap was found. Still unmeasured, like the hints.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public PipeOptions Pipe { get; set; } = new();

    public PodOptions Pod { get; set; } = new();

    public AudioOptions Audio { get; set; } = new();

    public DebugBridgeOptions DebugBridge { get; set; } = new();

    public SimulationOptions Simulation { get; set; } = new();

    public sealed class PipeOptions
    {
        public string Name { get; set; } = PipeProtocol.DefaultPipeName;
    }

    public sealed class PodOptions
    {
        /// <summary>Handshake timeout assigned to real WinUSB transports (docs/service/16-pod-protocol.md §16.2).</summary>
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Real USB Pod discovery (docs/service/03-macro-architecture.md §3.2). Always on in a deployment; switched off by the test host so parallel test runs
        /// never open a physical Pod plugged into the developer's machine.
        /// </summary>
        public bool UsbEnabled { get; set; } = true;
    }

    public sealed class AudioOptions
    {
        /// <summary>
        /// Real Core Audio discovery and control (docs/service/03-macro-architecture.md §3.3, §3.5). Always on in a deployment; switched off by the test host so a
        /// test run never touches the developer's real audio devices. Can run alongside simulated endpoints.
        /// </summary>
        public bool CoreAudioEnabled { get; set; } = true;
    }

    /// <summary>
    /// Debug bridge (docs/service/09-debug-bridge.md §9). Only honored by AURIS_DEBUG_BRIDGE builds; a Release binary
    /// does not contain the bridge at all and only logs that the setting is ignored.
    /// </summary>
    public sealed class DebugBridgeOptions
    {
        public bool Enabled { get; set; }

        /// <summary>Generous: chosen for a Handshake typed by hand; whether it should still differ from the USB value is open (docs/service/14-open-items.md).</summary>
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// In-process simulated Pods and audio endpoints, for automated tests and hardware-free development. Not the debug
    /// bridge (docs/service/09-debug-bridge.md §9): nothing here opens any external surface.
    /// </summary>
    public sealed class SimulationOptions
    {
        public bool Enabled { get; set; }

        public List<SimulatedPodOptions> Pods { get; set; } = [];

        public List<SimulatedAudioEndpointOptions> AudioEndpoints { get; set; } = [];
    }

    public sealed class SimulatedPodOptions
    {
        public string Serial { get; set; } = "";

        public ushort ProtocolVersion { get; set; } = Contracts.Protocol.ProtocolInfo.Version;

        /// <summary>The build the Pod reports in its Handshake (docs/root/05-interoperability.md §5.7).</summary>
        public Contracts.Protocol.PodBuildType BuildType { get; set; } = Contracts.Protocol.PodBuildType.Release;
    }

    public sealed class SimulatedAudioEndpointOptions
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public AudioFlow Flow { get; set; } = AudioFlow.Capture;

        public double Volume { get; set; } = 0.5;

        public bool Muted { get; set; }

        /// <summary>Identity metadata reported with the endpoint (docs/service/17-audio-endpoint-identity.md §17), e.g. <c>USB\VID_1234&amp;PID_5678\SERIAL</c>.</summary>
        public string? HardwareInstanceId { get; set; }

        public Guid? ContainerId { get; set; }
    }
}
