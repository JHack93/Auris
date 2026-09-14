using Auris.Contracts.Pipe;

namespace Auris.Service.Hosting;

/// <summary>
/// Static deployment configuration bound from appsettings.json section <c>Auris</c>.
/// Distinct from runtime-changeable service settings owned by Settings Manager (src/Auris.Service/CLAUDE.md §3.8).
/// </summary>
public sealed class AurisOptions
{
    public const string SectionName = "Auris";

    /// <summary>Overrides <c>%ProgramData%\Auris</c> (root CLAUDE.md §4.4). Intended for tests and development only.</summary>
    public string? DataDirectory { get; set; }

    public PipeOptions Pipe { get; set; } = new();

    public PodOptions Pod { get; set; } = new();

    public AudioOptions Audio { get; set; } = new();

    public PairingOptions Pairing { get; set; } = new();

    public DebugBridgeOptions DebugBridge { get; set; } = new();

    public SimulationOptions Simulation { get; set; } = new();

    public sealed class PipeOptions
    {
        public string Name { get; set; } = PipeProtocol.DefaultPipeName;

        /// <summary>src/Auris.Service/CLAUDE.md §10.1 — reject clients not in the active console session.</summary>
        public bool RequireActiveConsoleSession { get; set; } = true;
    }

    public sealed class PodOptions
    {
        /// <summary>Handshake timeout assigned to real WinUSB transports (src/Auris.Service/CLAUDE.md §16.2).</summary>
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Real USB Pod discovery (§3.2). Always on in a deployment; switched off by the test host so parallel test runs
        /// never open a physical Pod plugged into the developer's machine.
        /// </summary>
        public bool UsbEnabled { get; set; } = true;
    }

    public sealed class AudioOptions
    {
        /// <summary>
        /// Real Core Audio discovery and control (§3.3, §3.5). Always on in a deployment; switched off by the test host so a
        /// test run never touches the developer's real audio devices. Can run alongside simulated endpoints.
        /// </summary>
        public bool CoreAudioEnabled { get; set; } = true;
    }

    public sealed class PairingOptions
    {
        /// <summary>Provisional default for the open exclusivity policy (src/Auris.Service/CLAUDE.md §14).</summary>
        public bool ExclusiveEndpoints { get; set; } = true;

        /// <summary>
        /// Sliding timeout of echo suppression (src/Auris.Service/CLAUDE.md §3.6). Decided to become the runtime setting
        /// <c>change-timeout-ms</c> (§3.8.1); still here until the settings catalog work (§15.6).
        /// </summary>
        public TimeSpan ChangeTimeout { get; set; } = TimeSpan.FromMilliseconds(1500);
    }

    /// <summary>
    /// Debug bridge (src/Auris.Service/CLAUDE.md §9). Only honored by AURIS_DEBUG_BRIDGE builds; a Release binary
    /// does not contain the bridge at all and only logs that the setting is ignored.
    /// </summary>
    public sealed class DebugBridgeOptions
    {
        public bool Enabled { get; set; }

        /// <summary>Generous on purpose: a Handshake reply is typed by hand at the Virtual Pod console (§16.2).</summary>
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// In-process simulated Pods and audio endpoints, for automated tests and hardware-free development. Not the debug
    /// bridge (§9): nothing here opens any external surface.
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
    }

    public sealed class SimulatedAudioEndpointOptions
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public AudioFlow Flow { get; set; } = AudioFlow.Capture;

        public double Volume { get; set; } = 0.5;

        public bool Muted { get; set; }

        /// <summary>Identity metadata reported with the endpoint (§17), e.g. <c>USB\VID_1234&amp;PID_5678\SERIAL</c>.</summary>
        public string? HardwareInstanceId { get; set; }

        public Guid? ContainerId { get; set; }
    }
}
