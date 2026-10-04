using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Startup;

/// <summary>
/// One Nexus per interactive login session (docs/nexus/03-lifecycle.md §3.2). Both handles are <c>Local\</c>, not
/// <c>Global\</c>, on purpose: a second logged-in user (Fast User Switching, a separate RDP session) gets their own
/// Nexus, matching Service's pipe ACL being scoped to the active console session rather than to the machine
/// (docs/service/10-security.md §10.1).
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    // docs/nexus/03-lifecycle.md §3.6: a Debug build uses its own pair of names, so launching it while an installed Nexus runs starts a second,
    // independent instance instead of bringing the installed one forward and exiting.
    private static readonly string MutexName = $@"Local\Auris.Nexus{Hosting.BuildIdentity.InstanceSuffix}.SingleInstance";

    /// <summary>
    /// The "bring the existing window to front" mechanism (docs/nexus/03-lifecycle.md §3.2), the smallest thing that works: a
    /// named auto-reset event the first instance waits on. No second pipe, no window-message plumbing, and
    /// deliberately distinct from Service's own pipe, which this has nothing to do with.
    /// </summary>
    private static readonly string ActivationEventName = $@"Local\Auris.Nexus{Hosting.BuildIdentity.InstanceSuffix}.Activate";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private readonly CancellationTokenSource _cts = new();
    private readonly ILogger<SingleInstanceGuard> _logger;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activation, ILogger<SingleInstanceGuard> logger)
    {
        _mutex = mutex;
        _activation = activation;
        _logger = logger;
    }

    /// <summary>
    /// Returns the guard when this process is the only instance. Returns <c>null</c> when another one already holds
    /// it — having first signalled that instance to restore and foreground itself, so this process can exit at once
    /// without ever opening a window.
    /// </summary>
    public static SingleInstanceGuard? Acquire(ILogger<SingleInstanceGuard> logger)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var isOwner);
        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);

        if (isOwner)
        {
            return new SingleInstanceGuard(mutex, activation, logger);
        }

        logger.LogInformation("Another Auris Nexus instance owns this session; asking it to come forward");
        activation.Set();
        activation.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>Raised on the pool when a second launch asks this instance to restore and foreground itself.</summary>
    public event Action? ActivationRequested;

    public void ListenForActivation()
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                var signalled = await Task.Run(() => WaitHandle.WaitAny([_activation, _cts.Token.WaitHandle]));
                if (signalled != 0 || _cts.IsCancellationRequested)
                {
                    return;
                }

                _logger.LogDebug("A second launch asked this instance to come forward");
                ActivationRequested?.Invoke();
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Never owned, or already released — nothing to undo.
        }

        _mutex.Dispose();
        _activation.Dispose();
        _cts.Dispose();
    }
}
