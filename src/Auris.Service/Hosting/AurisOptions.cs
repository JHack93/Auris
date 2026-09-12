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

    public PairingOptions Pairing { get; set; } = new();

    public SimulationOptions Simulation { get; set; } = new();

    public sealed class PipeOptions
    {
        public string Name { get; set; } = PipeProtocol.DefaultPipeName;

        /// <summary>src/Auris.Service/CLAUDE.md §10.1 — reject clients not in the active console session.</summary>
        public bool RequireActiveConsoleSession { get; set; } = true;
    }

    public sealed class PodOptions
    {
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(3);
    }

    public sealed class PairingOptions
    {
        /// <summary>Provisional default for the open exclusivity policy (src/Auris.Service/CLAUDE.md §14).</summary>
        public bool ExclusiveEndpoints { get; set; } = true;

        /// <summary>Provisional sliding timeout for echo suppression (src/Auris.Service/CLAUDE.md §3.6, §14).</summary>
        public TimeSpan GestureTimeout { get; set; } = TimeSpan.FromMilliseconds(1500);
    }

    /// <summary>
    /// In-process simulated Pods and audio endpoints, used while the real WinUSB / Core Audio
    /// backends do not exist yet. Not the debug bridge (§9): nothing here opens any external surface.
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
    }
}
