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
    private readonly List<Action<AudioState>> _subscribers = [];
    private readonly List<(Func<AudioState, bool> Predicate, TaskCompletionSource<AudioState> Waiter)> _waiters = [];
    private readonly List<AudioState> _heldNotifications = [];
    private AudioState _state = initial;
    private bool _holdNotifications;

    public AudioEndpointInfo Info { get; } = info;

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
        Apply(new AudioState(volume ?? State.Volume, muted ?? State.Muted));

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
        Action<AudioState>[] subscribers;
        AudioState[] held;
        lock (_gate)
        {
            _holdNotifications = false;
            subscribers = [.. _subscribers];
            held = [.. _heldNotifications];
            _heldNotifications.Clear();
        }

        foreach (var state in held)
        {
            foreach (var subscriber in subscribers)
            {
                subscriber(state);
            }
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

    internal void Apply(AudioState state)
    {
        Action<AudioState>[] subscribers;
        lock (_gate)
        {
            if (_state == state)
            {
                return; // Core Audio does not notify for a no-op write either
            }

            _state = state;
            if (_holdNotifications)
            {
                _heldNotifications.Add(state);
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
            subscriber(state);
        }
    }

    internal IDisposable Subscribe(Action<AudioState> onChanged)
    {
        lock (_gate)
        {
            _subscribers.Add(onChanged);
        }

        return new Unsubscriber(this, onChanged);
    }

    private sealed class Unsubscriber(SimulatedAudioEndpoint owner, Action<AudioState> callback) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._subscribers.Remove(callback);
            }
        }
    }
}

/// <summary>Simulated counterpart of the future Core Audio backend: discovery source and endpoint provider in one.</summary>
public sealed class SimulatedAudioSystem : IAudioDiscoverySource, IAudioEndpointProvider
{
    private readonly ConcurrentDictionary<string, SimulatedAudioEndpoint> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<SimulatedAudioSystem> _logger;
    private IAudioDiscoverySink? _sink;

    public SimulatedAudioSystem(IOptions<AurisOptions> options, ILogger<SimulatedAudioSystem> logger)
    {
        _logger = logger;
        foreach (var endpoint in options.Value.Simulation.AudioEndpoints)
        {
            AddEndpoint(endpoint.Id, endpoint.Name, endpoint.Flow, (float)endpoint.Volume, endpoint.Muted);
        }
    }

    public string Name => "simulation";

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

    public SimulatedAudioEndpoint AddEndpoint(string id, string name, AudioFlow flow = AudioFlow.Capture, float volume = 0.5f, bool muted = false)
    {
        var endpoint = new SimulatedAudioEndpoint(new AudioEndpointInfo(id, name, flow), new AudioState(volume, muted));
        if (!_endpoints.TryAdd(id, endpoint))
        {
            throw new InvalidOperationException($"Simulated endpoint {id} already exists.");
        }

        _logger.LogInformation("Simulated audio endpoint {EndpointId} ({Name}) added", id, name);
        _sink?.OnEndpointArrived(endpoint.Info);
        return endpoint;
    }

    public void RemoveEndpoint(string id)
    {
        if (_endpoints.TryRemove(id, out _))
        {
            _sink?.OnEndpointDeparted(id);
        }
    }

    public SimulatedAudioEndpoint Get(string id) => _endpoints[id];

    public bool TryOpen(string endpointId, out IAudioEndpointControl? control)
    {
        control = _endpoints.TryGetValue(endpointId, out var endpoint) ? new Control(endpoint) : null;
        return control is not null;
    }

    private sealed class Control(SimulatedAudioEndpoint endpoint) : IAudioEndpointControl
    {
        public string EndpointId => endpoint.Info.EndpointId;

        public AudioState GetState() => endpoint.State;

        public void SetVolume(float volume) => endpoint.Apply(endpoint.State with { Volume = volume });

        public void SetMute(bool muted) => endpoint.Apply(endpoint.State with { Muted = muted });

        public IDisposable Subscribe(Action<AudioState> onChanged) => endpoint.Subscribe(onChanged);

        public void Dispose()
        {
        }
    }
}
