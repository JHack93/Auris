#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Trace;

/// <summary>
/// Owns the trace subscription and the log it fills (docs/nexus/07-release-variants.md §7.3). A singleton, and the
/// subscription lives on the pipe connection rather than on any one component, which is what lets the docked panel
/// keep receiving while the user works on an unrelated page, and lets the panel move between dock states without a
/// re-subscribe-from-scratch flicker.
///
/// Two of Service's properties matter here and are honoured rather than assumed away: a subscription is never
/// exclusive (two terminals may watch one Pod at different levels — Service filters delivery per session against
/// the maximum anyone asked for), and there is no poll-and-refresh counterpart to any of this.
/// </summary>
public sealed class TraceController : IDisposable
{
    private readonly NexusClient _client;
    private readonly ILogger<TraceController> _logger;
    private readonly Lazy<TraceLog> _log;

    public TraceController(NexusClient client, ILogger<TraceController> logger, Settings.LocalSettingsStore? settings = null)
    {
        _client = client;
        _logger = logger;

        // Created on first use, which is after startup has loaded the local settings: its capacity is a developer
        // setting read once, and this singleton can be constructed before that load.
        _log = new Lazy<TraceLog>(() => new TraceLog(settings is null ? TraceLog.DefaultCapacity : Settings.DevConnectionSettings.TraceHistory(settings)));

        _client.TraceFrame += OnFrame;
        _client.TraceSummary += OnSummary;
        _client.TraceDropped += OnDropped;

        // A reconnect drops the subscription with the connection. Re-arming it from here keeps an open terminal
        // working across a Service restart instead of going quietly dead while still looking live.
        _client.Hydrated += OnHydrated;
    }

    public TraceLog Log => _log.Value;

    /// <summary>Null means <c>--all</c>: every Pod, with serials interleaved (docs/nexus/07-release-variants.md §7.3's grouping key).</summary>
    public string? Serial { get; private set; }

    public TraceLevel Level { get; private set; } = TraceLevel.Semantic;

    public TraceSubscriptionInfo? Subscription { get; private set; }

    public string? Error { get; private set; }

    public event Action? Changed;

    /// <summary>
    /// Points the subscription at a Pod (or all of them) at one verbosity. Clears the log first: lines from the
    /// previous target would otherwise sit above the new ones looking as though they belonged to it.
    /// </summary>
    public async Task SubscribeAsync(string? serial, TraceLevel level, CancellationToken cancellationToken = default)
    {
        Serial = serial;
        Level = level;
        Error = null;
        Log.Clear();

        try
        {
            Subscription = await _client.TraceAsync(serial, level, cancellationToken);
            _logger.LogDebug("Tracing {Target} at {Level}", Subscription.Target, Subscription.Level);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A Dev-Release Nexus pointed at a normal-release Service gets `unknown-command` here, which docs/nexus/07-release-variants.md §7.1
            // calls expected behaviour rather than a fault — so it is reported to the user and nothing more.
            Subscription = null;
            Error = ex.Message;
            _logger.LogWarning(ex, "Couldn't subscribe to the trace stream");
        }

        Changed?.Invoke();
    }

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        SubscribeAsync(Serial, TraceLevel.Off, cancellationToken);

    private void OnHydrated(NexusSnapshot snapshot)
    {
        if (Subscription is null || Level == TraceLevel.Off)
        {
            return;
        }

        _ = SubscribeAfterReconnectAsync();
    }

    private async Task SubscribeAfterReconnectAsync()
    {
        try
        {
            Subscription = await _client.TraceAsync(Serial, Level);
            _logger.LogDebug("Re-armed the trace subscription after a reconnect");
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't re-arm the trace subscription after a reconnect");
        }
    }

    private void OnFrame(TraceFrameInfo frame) => Log.Add(frame);

    private void OnSummary(TraceSummaryInfo summary) => Log.Add(summary);

    private void OnDropped(TraceDroppedInfo dropped) => Log.Add(dropped);

    public void Dispose()
    {
        _client.TraceFrame -= OnFrame;
        _client.TraceSummary -= OnSummary;
        _client.TraceDropped -= OnDropped;
        _client.Hydrated -= OnHydrated;
    }
}
#endif
