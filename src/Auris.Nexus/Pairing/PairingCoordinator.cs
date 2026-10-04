using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Pairing;

/// <summary>
/// The one pairing implementation (docs/nexus/06-pairing-ux.md §6). Pairing can be started from either side — a
/// Pod's Pairing tab (docs/nexus/05-screens.md §5.3) or a card's own detail page (docs/nexus/05-screens.md §5.6) — and that is exactly why the call lives here
/// rather than inlined into either component: there is one implementation, not two that happen to agree today.
///
/// It also owns the steal. Service's <c>pair</c> replaces *this* Pod's previous association and says nothing about
/// clearing the target endpoint's existing one (docs/service/15-implementation.md §15.4), so taking a claimed card means
/// <c>unpair</c> on its current owner first, then <c>pair</c>. The two are not atomic — a narrow race with another
/// client is possible between them — which is accepted for a local single-desktop tool, because the resulting
/// broadcast is authoritative either way: this UI can end up briefly stale, never silently wrong.
/// </summary>
public sealed class PairingCoordinator(NexusClient client, NexusState state, ILogger<PairingCoordinator> logger)
{
    /// <summary>
    /// Points <paramref name="serial"/> at <paramref name="audioId"/>, stealing the card from whichever Pod holds
    /// it. Hydrates the new pair immediately afterwards: <c>pair-changed</c> only reports the *next* change (docs/nexus/04-communication.md §4),
    /// so without this pull the device preview (docs/nexus/08-theming.md §8.6) stays blank until something happens to move it.
    /// </summary>
    public async Task<PairOutcome> PairAsync(string serial, string audioId, CancellationToken cancellationToken = default)
    {
        var currentOwner = state.OwnerOf(audioId);
        var stolenFrom = currentOwner is not null && !currentOwner.Equals(serial, StringComparison.OrdinalIgnoreCase)
            ? currentOwner
            : null;

        try
        {
            if (stolenFrom is not null)
            {
                logger.LogInformation("Taking {Audio} from {Owner} for {Serial}", audioId, stolenFrom, serial);
                await client.UnpairAsync(stolenFrom, cancellationToken);
            }

            await client.PairAsync(serial, audioId, cancellationToken: cancellationToken);
            await HydratePairAsync(serial, cancellationToken);

            return PairOutcome.Ok(stolenFrom);
        }
        catch (NexusCommandException ex)
        {
            logger.LogWarning(ex, "Pairing {Serial} to {Audio} failed", serial, audioId);
            return PairOutcome.Failed(ex.Message);
        }
    }

    /// <summary>Releases a Pod's card. The Pod stays known and simply becomes orphaned (docs/service/06-entity-lifecycle.md §6.2's state model).</summary>
    public async Task<PairOutcome> UnpairAsync(string serial, CancellationToken cancellationToken = default)
    {
        try
        {
            await client.UnpairAsync(serial, cancellationToken);
            await HydratePairAsync(serial, cancellationToken);
            return PairOutcome.Ok(null);
        }
        catch (NexusCommandException ex)
        {
            logger.LogWarning(ex, "Unpairing {Serial} failed", serial);
            return PairOutcome.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Pulls one pair's live state into the mirror. <c>TryPairStatus</c> rather than <c>PairStatus</c> because an
    /// unpaired Pod legitimately has none, and a Pod unpaired a moment ago is exactly the case this runs in.
    /// </summary>
    private async Task HydratePairAsync(string serial, CancellationToken cancellationToken)
    {
        var pair = await client.TryPairStatusAsync(serial, cancellationToken);
        state.ApplyPair(serial, pair);
    }
}

/// <summary>
/// What a pairing attempt did. <see cref="StolenFrom"/> is the Pod that lost the card, so the screen can say so
/// afterwards rather than leaving the user to notice a second Pod quietly change state.
/// </summary>
public sealed record PairOutcome(bool Succeeded, string? StolenFrom, string? Error)
{
    public static PairOutcome Ok(string? stolenFrom) => new(true, stolenFrom, null);

    public static PairOutcome Failed(string error) => new(false, null, error);
}
