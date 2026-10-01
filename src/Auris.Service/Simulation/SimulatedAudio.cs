using System.Collections.Concurrent;
using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Simulation;

/// <summary>One simulated endpoint: behaves like <c>IAudioEndpointVolume</c> including change notifications for own writes.</summary>
public sealed class SimulatedAudioEndpoint(AudioEndpointInfo info, AudioState initial)
{
    private readonly Lock _gate = new();
    private readonly List<Action<AudioChange>> _subscribers = [];
    private readonly List<(Func<AudioState, bool> Predicate, TaskCompletionSource<AudioState> Waiter)> _waiters = [];
    private readonly List<(int Count, TaskCompletionSource Waiter)> _subscriberWaiters = [];
    private readonly List<AudioChange> _heldNotifications = [];
    private AudioState _state = initial;
    private AudioEndpointInfo _info = info;
    private bool _holdNotifications;
    private bool _failing;

    public AudioEndpointInfo Info
    {
        get
        {
            lock (_gate)
            {
                return _info;
            }
        }
    }

    public AudioState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Event context of the last change applied (Guid.Empty for external changes).</summary>
    public Guid LastEventContext { get; private set; }

    public int SubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _subscribers.Count;
            }
        }
    }

    /// <summary>A change made by something other than Auris (another app, the Windows mixer).</summary>
    public void SimulateExternalChange(float? volume = null, bool? muted = null) =>
        Apply(new AudioState(volume ?? State.Volume, muted ?? State.Muted), Guid.Empty);

    /// <summary>
    /// Values still change immediately, but change notifications queue up until <see cref="ReleaseNotifications"/> — the
    /// way real Core Audio notifications can arrive well after the write that caused them.
    /// </summary>
    public void HoldNotifications()
    {
        lock (_gate)
        {
            _holdNotifications = true;
        }
    }

    public void ReleaseNotifications()
    {
        Action<AudioChange>[] subscribers;
        AudioChange[] held;
        lock (_gate)
        {
            _holdNotifications = false;
            subscribers = [.. _subscribers];
            held = [.. _heldNotifications];
            _heldNotifications.Clear();
        }

        foreach (var change in held)
        {
            foreach (var subscriber in subscribers)
            {
                subscriber(change);
            }
        }
    }

    /// <summary>Waits until exactly <paramref name="count"/> subscriptions are open on this endpoint.</summary>
    public Task WaitForSubscriberCountAsync(int count, TimeSpan? timeout = null)
    {
        lock (_gate)
        {
            if (_subscribers.Count == count)
            {
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _subscriberWaiters.Add((count, waiter));
            return waiter.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(5));
        }
    }

    public Task<AudioState> WaitForStateAsync(Func<AudioState, bool> predicate, TimeSpan? timeout = null)
    {
        lock (_gate)
        {
            if (predicate(_state))
            {
                return Task.FromResult(_state);
            }

            var waiter = new TaskCompletionSource<AudioState>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((predicate, waiter));
            return waiter.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(5));
        }
    }

    private readonly ManualResetEventSlim _writesOpen = new(initialState: true);
    private readonly SemaphoreSlim _writeHeld = new(0);
    private readonly ConcurrentQueue<AudioState> _writes = new();

    /// <summary>Every write made through an opened control, in order — what Auris asked the endpoint to become.</summary>
    public IReadOnlyCollection<AudioState> Writes => _writes;

    /// <summary>
    /// Writes through an opened control block until <see cref="ReleaseWrites"/>, the way a Core Audio call can stall
    /// (during a device change, for instance). The caller is blocked, as it would be on the real call.
    /// </summary>
    public void HoldWrites() => _writesOpen.Reset();

    public void ReleaseWrites() => _writesOpen.Set();

    /// <summary>Completes once a write is blocked by <see cref="HoldWrites"/>.</summary>
    public Task WaitForHeldWriteAsync(TimeSpan? timeout = null) => _writeHeld.WaitAsync(timeout ?? TimeSpan.FromSeconds(5)).ContinueWith(
        static t => { if (!t.Result) { throw new TimeoutException("No write was held."); } }, TaskScheduler.Default);

    internal void Write(Func<AudioState, AudioState> change, Guid eventContext)
    {
        if (!_writesOpen.IsSet)
        {
            _writeHeld.Release();
            _writesOpen.Wait();
        }

        var state = change(Read());
        _writes.Enqueue(state);
        Apply(state, eventContext);
    }

    internal bool IsFailing
    {
        get
        {
            lock (_gate)
            {
                return _failing;
            }
        }
    }

    /// <summary>Every call on an opened control throws, as Core Audio does with <c>AUDCLNT_E_DEVICE_INVALIDATED</c>.</summary>
    internal void SetFailing(bool failing)
    {
        lock (_gate)
        {
            _failing = failing;
        }
    }

    /// <summary>Like a rename in Windows Sound settings: only the names change, never the hardware facts.</summary>
    internal AudioEndpointInfo Rename(string endpointName)
    {
        lock (_gate)
        {
            _info = _info with
            {
                EndpointName = endpointName,
                FriendlyName = _info.AdapterName is { } adapter ? $"{endpointName} ({adapter})" : endpointName,
            };
            return _info;
        }
    }

    internal void Apply(AudioState state, Guid eventContext)
    {
        Action<AudioChange>[] subscribers;
        var change = new AudioChange(state, eventContext);
        lock (_gate)
        {
            ThrowIfFailing();
            if (_state == state)
            {
                return; // Core Audio does not notify for a no-op write either
            }

            _state = state;
            LastEventContext = eventContext;
            if (_holdNotifications)
            {
                _heldNotifications.Add(change);
                subscribers = [];
            }
            else
            {
                subscribers = [.. _subscribers];
            }

            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_waiters[i].Predicate(state))
                {
                    _waiters[i].Waiter.TrySetResult(state);
                    _waiters.RemoveAt(i);
                }
            }
        }

        foreach (var subscriber in subscribers)
        {
            subscriber(change);
        }
    }

    internal AudioState Read()
    {
        lock (_gate)
        {
            ThrowIfFailing();
            return _state;
        }
    }

    internal IDisposable Subscribe(Action<AudioChange> onChanged)
    {
        lock (_gate)
        {
            ThrowIfFailing();
            _subscribers.Add(onChanged);
            ReleaseSubscriberWaiters();
        }

        return new Unsubscriber(this, onChanged);
    }

    /// <summary>
    /// Called with the gate held. A pair activates and deactivates its AudioLink from its own mailbox loop, so a
    /// subscription arrives and departs strictly after whatever event told the rest of the service about it — an
    /// assertion on the count has to wait for the count, not for the announcement.
    /// </summary>
    private void ReleaseSubscriberWaiters()
    {
        for (var i = _subscriberWaiters.Count - 1; i >= 0; i--)
        {
            if (_subscriberWaiters[i].Count == _subscribers.Count)
            {
                _subscriberWaiters[i].Waiter.TrySetResult();
                _subscriberWaiters.RemoveAt(i);
            }
        }
    }

    private void ThrowIfFailing()
    {
        if (_failing)
        {
            throw new AudioEndpointUnavailableException(_info.EndpointId);
        }
    }

    private sealed class Unsubscriber(SimulatedAudioEndpoint owner, Action<AudioChange> callback) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._subscribers.Remove(callback);
                owner.ReleaseSubscriberWaiters();
            }
        }
    }
}

/// <summary>Simulated counterpart of the Core Audio backend: discovery source and endpoint provider in one.</summary>
public sealed class SimulatedAudioSystem : IAudioDiscoverySource, IAudioEndpointProvider
{
    private readonly ConcurrentDictionary<string, SimulatedAudioEndpoint> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SimulatedAudioEndpoint> _vanished = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<SimulatedAudioSystem> _logger;
    private IAudioDiscoverySink? _sink;
    private int _unavailableReports;

    public SimulatedAudioSystem(IOptions<AurisOptions> options, ILogger<SimulatedAudioSystem> logger)
    {
        _logger = logger;
        foreach (var endpoint in options.Value.Simulation.AudioEndpoints)
        {
            AddEndpoint(endpoint.Id, endpoint.Name, endpoint.Flow, (float)endpoint.Volume, endpoint.Muted, endpoint.HardwareInstanceId, endpoint.ContainerId);
        }
    }

    public string Name => "simulation";

    /// <summary>How many times an opened endpoint was reported unavailable (<see cref="ReportUnavailable"/>).</summary>
    public int UnavailableReports => Volatile.Read(ref _unavailableReports);

    public Task StartAsync(IAudioDiscoverySink sink, CancellationToken cancellationToken)
    {
        _sink = sink;
        foreach (var endpoint in _endpoints.Values)
        {
            sink.OnEndpointArrived(endpoint.Info);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sink = null;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Adds a present endpoint. Unless given, its identity metadata is that of a device of its own, stable across removal
    /// and re-adding under a new raw ID: a genuine-looking hardware instance ID derived from <paramref name="name"/>, and a
    /// fixed slot — so simulated endpoints are recognized again the way a real serial-bearing device is.
    /// </summary>
    public SimulatedAudioEndpoint AddEndpoint(
        string id,
        string name,
        AudioFlow flow = AudioFlow.Capture,
        float volume = 0.5f,
        bool muted = false,
        string? hardwareInstanceId = null,
        Guid? containerId = null,
        AudioEndpointSlot? slot = null,
        string? adapterName = null,
        uint? formFactor = null)
    {
        var info = new AudioEndpointInfo(
            id,
            adapterName is null ? name : $"{name} ({adapterName})",
            flow,
            hardwareInstanceId ?? $@"SIM\AUDIO\{name.Replace('\\', '_').Replace('&', '_')}",
            containerId,
            EndpointName: name,
            AdapterName: adapterName,
            Slot: slot ?? new AudioEndpointSlot(@"\sim", 0),
            FormFactor: formFactor);
        var endpoint = new SimulatedAudioEndpoint(info, new AudioState(volume, muted));
        if (!_endpoints.TryAdd(id, endpoint))
        {
            throw new InvalidOperationException($"Simulated endpoint {id} already exists.");
        }

        _vanished.TryRemove(id, out _);
        _logger.LogInformation("Simulated audio endpoint {EndpointId} ({Name}) added", id, name);
        _sink?.OnEndpointArrived(endpoint.Info);
        return endpoint;
    }

    public void RemoveEndpoint(string id)
    {
        if (_endpoints.TryRemove(id, out var endpoint))
        {
            endpoint.SetFailing(true);
            _sink?.OnEndpointDeparted(id);
        }
    }

    /// <summary>A rename in Windows Sound settings (<c>OnPropertyValueChanged</c>), reported as a refreshed arrival.</summary>
    public void RenameEndpoint(string id, string endpointName) => _sink?.OnEndpointArrived(_endpoints[id].Rename(endpointName));

    /// <summary>
    /// The endpoint disappears without any notification yet — the gap in which an opened control fails before
    /// <c>OnDeviceRemoved</c> arrives. Its departure is reported only once someone reports it unavailable.
    /// </summary>
    public void VanishSilently(string id)
    {
        if (_endpoints.TryRemove(id, out var endpoint))
        {
            endpoint.SetFailing(true);
            _vanished[id] = endpoint;
        }
    }

    /// <summary>The endpoint stays present but every call on it fails until <see cref="RecoverEndpoint"/>.</summary>
    public void FailEndpoint(string id) => _endpoints[id].SetFailing(true);

    public void RecoverEndpoint(string id) => _endpoints[id].SetFailing(false);

    public SimulatedAudioEndpoint Get(string id) => _endpoints[id];

    public bool TryOpen(string endpointId, out IAudioEndpointControl? control)
    {
        control = _endpoints.TryGetValue(endpointId, out var endpoint) && !endpoint.IsFailing ? new Control(endpoint) : null;
        return control is not null;
    }

    public void ReportUnavailable(string endpointId)
    {
        Interlocked.Increment(ref _unavailableReports);
        if (_vanished.TryRemove(endpointId, out _))
        {
            _sink?.OnEndpointDeparted(endpointId); // confirmed gone; a still-present endpoint is left alone
        }
    }

    private sealed class Control(SimulatedAudioEndpoint endpoint) : IAudioEndpointControl
    {
        public string EndpointId => endpoint.Info.EndpointId;

        public AudioState GetState() => endpoint.Read();

        public void SetVolume(float volume, Guid eventContext) => endpoint.Write(s => s with { Volume = volume }, eventContext);

        public void SetMute(bool muted, Guid eventContext) => endpoint.Write(s => s with { Muted = muted }, eventContext);

        public IDisposable Subscribe(Action<AudioChange> onChanged) => endpoint.Subscribe(onChanged);

        public void Dispose()
        {
        }
    }
}
