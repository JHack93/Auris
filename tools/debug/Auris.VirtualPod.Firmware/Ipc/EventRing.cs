namespace Auris.VirtualPod.Firmware.Ipc;

/// <summary>
/// src/Auris.Pod/src/ipc/event_ring.c: a bounded single-producer/single-consumer ring between the cores. A full ring refuses
/// the push (the producer decides what that means) and counts it (docs/pod/03-multicore.md §3.3, §3.5); the high-water
/// marks are Core 0's (<see cref="Core0.ControlLink"/>). The firmware's doorbell IRQ is <see cref="Doorbell"/>: it wakes the
/// consumer.
/// </summary>
public sealed class EventRing<T>(int capacity = EventRing<T>.DefaultCapacity)
    where T : struct
{
    /// <summary><c>POD_RING_CAPACITY</c>.</summary>
    public const int DefaultCapacity = 16;

    private readonly Queue<T> _items = new(capacity);
    private readonly Lock _gate = new();

    public int Capacity { get; } = capacity;

    /// <summary>Raised after every successful push, on the producer's thread.</summary>
    public event Action? Doorbell;

    public int Used
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    /// <summary>
    /// <c>event_ring_free</c>: slots a push can still fill. One slot is never used — the firmware's ring tells full from
    /// empty by <c>next_head == tail</c> — so <see cref="Capacity"/> holds one fewer item.
    /// </summary>
    public int Free => Capacity - 1 - Used;

    /// <summary>Saturates at <see cref="ushort.MaxValue"/>, as the firmware's 16-bit counter does.</summary>
    public int PushDropped { get; private set; }

    public bool TryPush(in T item)
    {
        lock (_gate)
        {
            if (_items.Count >= Capacity - 1)
            {
                PushDropped = Math.Min(PushDropped + 1, ushort.MaxValue);
                return false;
            }

            _items.Enqueue(item);
        }

        Doorbell?.Invoke();
        return true;
    }

    public bool TryPop(out T item)
    {
        lock (_gate)
        {
            return _items.TryDequeue(out item);
        }
    }
}

/// <summary>
/// src/Auris.Pod/src/ipc/state_mailbox.c and diag_mailbox.c: a single-slot, latest-wins mailbox. No capacity, so no
/// overflow policy; a reader always gets one whole snapshot. <see cref="Published"/> stands in for the other core
/// noticing on its next tick.
/// </summary>
public sealed class Mailbox<T>(T initial)
    where T : class
{
    private T _value = initial;

    public event Action<T>? Published;

    public T Read() => Volatile.Read(ref _value);

    public void Publish(T value)
    {
        Volatile.Write(ref _value, value);
        Published?.Invoke(value);
    }
}
