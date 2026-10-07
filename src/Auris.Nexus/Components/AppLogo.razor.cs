namespace Auris.Nexus.Components;

public partial class AppLogo
{
    // One per instance: two logos on a page (titlebar and Info) must not share a gradient id, or one of them paints
    // from a gradient that belongs to the other and vanishes with it.
    private readonly string _waveId = "auris-wave-" + Guid.NewGuid().ToString("N");
}
