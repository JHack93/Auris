using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.State;

namespace Auris.Nexus.Settings;

/// <summary>
/// The single list the Settings screen renders (src/Auris.Nexus/CLAUDE.md §5.4): Service's live catalog and Nexus's
/// own local settings merged into one, grouped by <see cref="SettingCategory"/> in declaration order (root §5.2).
/// The merge is the whole point of the two components sharing one <see cref="SettingInfo"/> shape — and it is why
/// applying a change has to look at <see cref="SettingInfo.Owner"/>, the only thing that says whether a value goes
/// down the pipe or into the local file.
/// </summary>
public sealed class SettingsView(NexusClient client, NexusState state, LocalSettingsStore local)
{
    public IReadOnlyList<SettingsCategoryGroup> Grouped() =>
        state.ServiceSettings
            .Concat(local.All().Where(setting => !LocalSettingsCatalog.IsHiddenFromSettingsPage(setting.Key)))
            .GroupBy(setting => setting.Category)
            .OrderBy(group => group.Key)
            .Select(group => new SettingsCategoryGroup(
                group.Key,
                [.. group.OrderBy(s => s.Owner).ThenBy(s => s.Key, StringComparer.OrdinalIgnoreCase)]))
            .ToList();

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await local.LoadAsync(cancellationToken);
        await state.LoadServiceSettingsAsync(cancellationToken);
    }

    public Task ApplyAsync(SettingInfo setting, string value, CancellationToken cancellationToken = default) =>
        setting.Owner switch
        {
            SettingOwner.Service => client.SetSettingAsync(setting.Key, value, cancellationToken),
            SettingOwner.Nexus => local.SetAsync(setting.Key, value, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting.Owner, "Unknown setting owner."),
        };

    public Task ResetAsync(SettingInfo setting, CancellationToken cancellationToken = default) =>
        setting.Owner switch
        {
            SettingOwner.Service => client.ResetSettingAsync(setting.Key, cancellationToken),
            SettingOwner.Nexus => local.ResetAsync(setting.Key, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting.Owner, "Unknown setting owner."),
        };
}

public sealed record SettingsCategoryGroup(SettingCategory Category, IReadOnlyList<SettingInfo> Settings);
