using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Settings;

/// <summary>
/// Brings Nexus's local copies of the mirrored settings (<see cref="MirroredSettings"/>) in line with Service's values,
/// which are authoritative (docs/root/05-interoperability.md §5.2). Runs whenever Service's value can be seen — once after startup, after
/// every reconnect (a changed value may have been missed while disconnected), and on every <c>setting-changed</c> push —
/// so a value set anywhere else, a raw pipe session included, reaches Nexus's own log too. Pushed, never polled (root CLAUDE.md §4.1).
/// </summary>
public sealed class SettingsMirror : IDisposable
{
    private readonly NexusClient _client;
    private readonly LocalSettingsStore _local;
    private readonly ILogger<SettingsMirror> _logger;

    public SettingsMirror(NexusClient client, LocalSettingsStore local, ILogger<SettingsMirror> logger)
    {
        _client = client;
        _local = local;
        _logger = logger;

        _client.SettingChanged += OnSettingChanged;
        _client.Hydrated += OnHydrated;
    }

    /// <summary>Pulls Service's catalog and copies every mirrored value that differs. Failure is logged, never thrown.</summary>
    public async Task SyncFromServiceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            foreach (var setting in await _client.GetSettingsAsync(cancellationToken))
            {
                await CopyAsync(setting, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The local copy stays as it was — which is exactly the value Nexus should keep running on meanwhile.
            _logger.LogWarning(ex, "Could not read Service's settings to mirror them; keeping the local copies");
        }
    }

    private async Task CopyAsync(SettingInfo setting, CancellationToken cancellationToken)
    {
        if (!MirroredSettings.TryGetLocalKey(setting.Key, out var localKey) || _local.Get(localKey) == setting.Value)
        {
            return;
        }

        try
        {
            await _local.SetAsync(localKey, setting.Value, cancellationToken);
            _logger.LogInformation("Mirrored {Key} = {Value} from Auris Service", setting.Key, setting.Value);
        }
        catch (ArgumentException ex)
        {
            // Service accepted a value this build's shared definition does not (a newer Service): keep ours.
            _logger.LogWarning(ex, "Service's {Key} = {Value} is not valid here; keeping the local copy", setting.Key, setting.Value);
        }
    }

    // Both handlers run on the client's own threads; the work is handed off so a slow disk never holds up the pipe.
    private void OnSettingChanged(SettingInfo setting) => _ = Task.Run(() => CopyAsync(setting, CancellationToken.None));

    private void OnHydrated(NexusSnapshot snapshot) => _ = Task.Run(() => SyncFromServiceAsync());

    public void Dispose()
    {
        _client.SettingChanged -= OnSettingChanged;
        _client.Hydrated -= OnHydrated;
    }
}
