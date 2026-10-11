using System.Text.Json.Nodes;

namespace Auris.PodTestBench.Suite;

/// <summary>
/// A view into the Pod's own state, where one exists: a Virtual Pod's mirror. A real Pod has none — its only window is
/// its screen — so on hardware every probe step is recorded as skipped and the scenario stands on the wire alone.
/// </summary>
/// <remarks>
/// The document's paths are the firmware mirror's (<c>pod_render_state_event_t</c>), camel-cased, enums as names:
/// <c>linkState</c> (WaitingHandshake, Active, Rejected, ServiceUnavailable, Updating), <c>syncState</c> (Confirmed,
/// Pending, Unanswered), <c>controllable</c>, <c>volume</c>, <c>muted</c>, <c>podName</c>, <c>audioAlias</c>,
/// <c>audioFlow</c>.
/// </remarks>
public interface IPodProbe
{
    /// <summary>Raised whenever the Pod's state may have changed, on any thread.</summary>
    event Action? Changed;

    JsonObject Read();
}
