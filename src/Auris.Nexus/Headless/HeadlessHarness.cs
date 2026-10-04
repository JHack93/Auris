using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Startup;
using Auris.Nexus.State;

namespace Auris.Nexus.Headless;

/// <summary>
/// Runs the whole back end — startup sequence, pipe client, state mirror — against a real Auris Service with no
/// window anywhere, printing what it sees. It exists because the back end is being built and tested before the
/// front end: this is how a live Service (or the Virtual Pod harness under tools/debug) is exercised end to end
/// without waiting for a single screen. Not a second command surface — everything it does goes through
/// <see cref="NexusClient"/>, the same object the UI will use (root CLAUDE.md §4.3).
/// </summary>
public static class HeadlessHarness
{
    public static async Task<int> RunAsync(
        StartupSequence startup,
        NexusClient client,
        NexusState state,
        bool skipServiceStart,
        CancellationToken cancellationToken)
    {
        startup.SkipServiceStart = skipServiceStart;

        client.ConnectionStateChanged += s => Console.WriteLine($"[connection] {s}");
        client.RawEvent += e => Console.WriteLine($"[event] {e.Event}");
        client.Hydrated += _ => Console.WriteLine("[hydrate] full re-read applied");
        startup.Progress += step => Console.WriteLine($"[startup] {step}");

        var result = await startup.RunAsync(cancellationToken);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"Startup failed at {result.FailedAt}: {result.Error}");
            return 1;
        }

        Print(state);

        Console.WriteLine();
        Console.WriteLine("Watching for events — Ctrl+C to exit.");
        state.Changed += () =>
        {
            // Pair state, not Pod state: volume/mute live on PairStateInfo only (docs/nexus/08-theming.md §8.6), and watching them move is
            // most of the point of running this against a real Service.
            var pairs = string.Join(
                " | ",
                state.Pods.Select(p => (Pod: p, Pair: state.FindPair(p.Serial)))
                    .Where(x => x.Pair is not null)
                    .Select(x => $"{x.Pod.Serial} vol={x.Pair!.Volume:0.##} muted={x.Pair.Muted} {x.Pair.ChannelState}"));

            Console.WriteLine(
                $"[state] {state.Pods.Count} pod(s), {state.Audio.Count} endpoint(s), {state.ConnectionState}"
                + (pairs.Length > 0 ? $" — {pairs}" : string.Empty));
        };

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }

        return 0;
    }

    private static void Print(NexusState state)
    {
        var status = state.ServiceStatus;
        Console.WriteLine();
        Console.WriteLine($"Auris Service {status?.ServiceVersion} — phase {status?.Phase}, protocol {status?.ProtocolVersion}");

        Console.WriteLine($"Pods ({state.Pods.Count}):");
        foreach (var pod in state.Pods)
        {
            var pair = state.FindPair(pod.Serial);
            var live = pair is null
                ? "no pair state"
                : $"volume {pair.Volume?.ToString("0.##") ?? "?"}, muted {pair.Muted?.ToString() ?? "?"}, channel {pair.ChannelState}";
            Console.WriteLine($"  {pod.Serial,-16} {pod.Status,-24} {pod.Name ?? "(unnamed)",-24} {live}");
        }

        Console.WriteLine($"Audio endpoints ({state.Audio.Count}):");
        foreach (var audio in state.Audio)
        {
            var owner = audio.PairedSerials.Count > 0 ? string.Join(",", audio.PairedSerials) : "-";
            Console.WriteLine($"  {audio.Flow,-8} {audio.Status,-14} {Truncate(audio.Name ?? audio.FriendlyName, 40),-40} paired: {owner}");
        }
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(length - 1)] + "…";
}
