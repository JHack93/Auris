namespace Auris.Service.Hosting;

/// <summary>
/// Which of the three configurations (docs/service/18-release-variants.md §18.3) this binary was compiled as. Reported by <c>describe-environment</c>
/// (docs/service/21-pipe-surface-audit.md §21) so a client never has to infer it from which commands happen to exist.
///
/// This is not a runtime flag that gates anything — a command a build must not have is absent from the catalog
/// rather than refused (docs/service/18-release-variants.md §18.3). It only describes what was compiled.
/// </summary>
public static class BuildVariant
{
#if AURIS_DEV_TOOLS
    public const bool DevToolsAvailable = true;
#else
    public const bool DevToolsAvailable = false;
#endif

#if AURIS_DEBUG_BRIDGE
    public const bool DebugBridgeCompiledIn = true;
#else
    public const bool DebugBridgeCompiledIn = false;
#endif

    /// <summary>The configuration name, derived from the two gates rather than stamped in separately.</summary>
    public static string Name => (DevToolsAvailable, DebugBridgeCompiledIn) switch
    {
        (true, true) => "Debug",
        (true, false) => "Dev-Release",
        _ => "Release",
    };
}
