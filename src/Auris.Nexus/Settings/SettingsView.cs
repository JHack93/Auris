using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.State;

namespace Auris.Nexus.Settings;

/// <summary>
/// The single list the Settings screen renders (docs/nexus/05-screens.md §5.4): Service's live catalog and Nexus's
/// own local settings merged into one, grouped by <see cref="SettingCategory"/> in declaration order (docs/root/05-interoperability.md §5.2).
/// The merge is the whole point of the two components sharing one <see cref="SettingInfo"/> shape — and it is why
/// applying a change has to look at <see cref="SettingInfo.Owner"/>, the only thing that says whether a value goes
/// down the pipe or into the local file.
///
/// A mirrored setting (<see cref="MirroredSettings"/>) is one row: Service's, written to Service and to the local copy
/// together. Nexus's copy is never a row of its own — except when Service's catalog is out of reach, where the copy
/// stands in so the user can still see and change what Nexus itself is doing.
/// </summary>
public sealed class SettingsView(NexusClient client, NexusState state, LocalSettingsStore local)
{
    public IReadOnlyList<SettingsCategoryGroup> Grouped()
    {
        var service = state.ServiceSettings;
        var mirroredShown = service.Where(s => MirroredSettings.TryGetLocalKey(s.Key, out _))
            .Select(s => MirroredSettings.ServiceToLocal[s.Key])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ownRows = local.All().Where(setting =>
            !MirroredSettings.IsLocalMirror(setting.Key) || StandsInForService(setting, mirroredShown, service.Count));

        return service
            .Concat(ownRows)
            .GroupBy(setting => setting.Category)
            .OrderBy(group => group.Key)
            .Select(group => new SettingsCategoryGroup(
                group.Key,
                // Within a category: what a user changes first, developer knobs after; then owner and key for a stable order.
                [.. group.OrderBy(s => s.IsDeveloperTool).ThenBy(s => s.Owner).ThenBy(s => s.Key, StringComparer.OrdinalIgnoreCase)]))
            .ToList();
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await local.LoadAsync(cancellationToken);
        await state.LoadServiceSettingsAsync(cancellationToken);
    }

    public async Task ApplyAsync(SettingInfo setting, string value, CancellationToken cancellationToken = default)
    {
        switch (setting.Owner)
        {
            case SettingOwner.Service:
                // The reply is applied to the mirror at once: the setting-changed push that also carries it may land
                // after the caller has already asked whether a restart is pending.
                state.ApplySetting(await client.SetSettingAsync(setting.Key, value, cancellationToken));
                if (MirroredSettings.TryGetLocalKey(setting.Key, out var localKey))
                {
                    // Written only once Service accepted it, so the two never disagree because of a refused value.
                    await local.SetAsync(localKey, value, cancellationToken);
                }

                break;
            case SettingOwner.Nexus:
                await local.SetAsync(setting.Key, value, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(setting), setting.Owner, "Unknown setting owner.");
        }
    }

    public async Task ResetAsync(SettingInfo setting, CancellationToken cancellationToken = default)
    {
        switch (setting.Owner)
        {
            case SettingOwner.Service:
                state.ApplySetting(await client.ResetSettingAsync(setting.Key, cancellationToken));
                if (MirroredSettings.TryGetLocalKey(setting.Key, out var localKey))
                {
                    await local.ResetAsync(localKey, cancellationToken);
                }

                break;
            case SettingOwner.Nexus:
                await local.ResetAsync(setting.Key, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(setting), setting.Owner, "Unknown setting owner.");
        }
    }

    /// <summary>
    /// A local copy is shown only while Service's catalog is unavailable altogether — never beside a Service row it
    /// mirrors — and a developer copy only in a build that has a developer surface at all.
    /// </summary>
    private static bool StandsInForService(SettingInfo copy, HashSet<string> mirroredShown, int serviceCount)
    {
        if (serviceCount > 0 || mirroredShown.Contains(copy.Key))
        {
            return false;
        }

#if AURIS_DEV_TOOLS
        return true;
#else
        return !copy.IsDeveloperTool;
#endif
    }
}

public sealed record SettingsCategoryGroup(SettingCategory Category, IReadOnlyList<SettingInfo> Settings);
