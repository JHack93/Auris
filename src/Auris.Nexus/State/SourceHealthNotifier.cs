using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.State;

/// <summary>
/// The first producer of notifications (docs/nexus/05-screens.md §5.9): a discovery source that is not running is a
/// condition — Pods, or sound cards, cannot be discovered — until Service reports it running again.
///
/// It re-reads the mirror on every change rather than reacting to particular events, so hydration, a pushed
/// <c>source-health-changed</c> and a reconnect to a different Service all come out the same way, and the center's
/// own de-duplication makes the re-assert free. A source that is no longer listed at all is treated as resolved.
/// </summary>
public sealed class SourceHealthNotifier : IDisposable
{
    private const string KeyPrefix = "source/";

    private readonly NexusState _state;
    private readonly NexusClient _client;
    private readonly NotificationCenter _notifications;
    private readonly ILogger<SourceHealthNotifier> _logger;

    public SourceHealthNotifier(NexusState state, NexusClient client, NotificationCenter notifications, ILogger<SourceHealthNotifier> logger)
    {
        _state = state;
        _client = client;
        _notifications = notifications;
        _logger = logger;

        _state.Changed += Evaluate;
        Evaluate(); // whatever is already known when this is first resolved
    }

    private void Evaluate()
    {
        var down = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in _state.Sources)
        {
            var key = Key(source);
            if (source.State == DiscoverySourceState.Running)
            {
                _notifications.Resolve(key);
                continue;
            }

            down.Add(key);
            var pods = source.Kind == DiscoverySourceKind.Pod;
            _notifications.RaiseCondition(
                key,
                NotificationTone.Danger,
                new NotificationText(pods ? "Notify_PodDiscoveryDown" : "Notify_AudioDiscoveryDown"),
                new NotificationText(pods ? "Notify_PodDiscoveryRestored" : "Notify_AudioDiscoveryRestored"),
                // Which source and why are internals: a developer build shows them, the user gets the sentence and the action.
                DevDetail.Only(source.Error is { Length: > 0 } error ? $"{source.Name}: {error}" : source.Name),
                new NotificationAction(new NotificationText("Notify_RestartDiscovery"), () => RestartAsync(source.Kind)));
        }

        foreach (var active in _notifications.Active)
        {
            if (active.ConditionKey is { } key && key.StartsWith(KeyPrefix, StringComparison.Ordinal) && !down.Contains(key))
            {
                _notifications.Resolve(key);
            }
        }
    }

    /// <summary>
    /// <c>re-enumerate</c> for that kind only, which restarts a dead source (docs/service/21-pipe-surface-audit.md §21). The
    /// outcome needs no handling here: it arrives as <c>source-health-changed</c> and resolves the condition, or not.
    /// </summary>
    private async Task RestartAsync(DiscoverySourceKind kind)
    {
        try
        {
            await _client.ReEnumerateAsync(pods: kind == DiscoverySourceKind.Pod, audio: kind == DiscoverySourceKind.Audio);
        }
        catch (Exception ex) when (ex is NexusCommandException or IOException or TimeoutException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Restarting {Kind} discovery failed", kind);
        }
    }

    private static string Key(DiscoverySourceInfo source) => $"{KeyPrefix}{source.Kind}/{source.Name}";

    public void Dispose() => _state.Changed -= Evaluate;
}
