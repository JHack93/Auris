namespace Auris.VirtualPod.Firmware.Ipc;

/// <summary>
/// src/Auris.Pod/src/ipc/diag_mailbox.c's two requests from the dev-tools page to Core 0: recording on or off (on at boot,
/// RAM only), and "Reset peaks". Each has one writer, as in the firmware: the flag is Core 1's, the reset request a
/// counter Core 1 increments and Core 0 compares with the last value it took. <see cref="Signalled"/> is the firmware's
/// <c>__sev()</c>: it wakes Core 0.
/// </summary>
public sealed class DiagControl
{
    private volatile bool _recording = true;
    private int _resetRequests;
    private int _resetSeen;

    public event Action? Signalled;

    /// <summary><c>pod_diag_recording</c>: either core.</summary>
    public bool Recording => _recording;

    /// <summary><c>pod_diag_set_recording</c>: Core 1.</summary>
    public void SetRecording(bool on)
    {
        _recording = on;
        Signalled?.Invoke();
    }

    /// <summary><c>pod_diag_request_reset</c>: Core 1.</summary>
    public void RequestReset()
    {
        Interlocked.Increment(ref _resetRequests);
        Signalled?.Invoke();
    }

    /// <summary><c>pod_diag_take_reset_request</c>: Core 0. True once for each request made since the last call.</summary>
    public bool TakeResetRequest()
    {
        var now = Volatile.Read(ref _resetRequests);
        if (now == _resetSeen)
        {
            return false;
        }

        _resetSeen = now;
        return true;
    }
}
