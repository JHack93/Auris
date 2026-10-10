using Auris.Contracts.Protocol;
using Auris.PodTestBench.Checks;
using Auris.PodTestBench.Protocol;
using Auris.PodTestBench.Session;

namespace Auris.PodTestBench.Tests;

/// <summary>Feeds hand-written frames, in wire order, to the threadless session tracker and invariant checker.</summary>
internal sealed class Wire
{
    private long _seq;
    private double _t;

    public SessionTracker Session { get; } = new();

    public InvariantChecker Checker { get; } = new();

    public Wire Out<T>(T message)
        where T : unmanaged, IControlMessage => Feed(FrameDirection.Out, ControlFrame.Encode(in message));

    public Wire In<T>(T message)
        where T : unmanaged, IControlMessage => Feed(FrameDirection.In, ControlFrame.Encode(in message));

    public Wire InBytes(params byte[] bytes) => Feed(FrameDirection.In, bytes);

    /// <summary>A session the Pod may act in: handshake answered, Paired and AudioAvailable confirmed at <paramref name="volume"/>.</summary>
    public Wire Controllable(ushort volume = 2000, byte muted = 0) =>
        Out(new HandshakeRequest())
            .InBytes(FakeTransport.Handshake())
            .Out(new StateSync { Volume = volume, Muted = muted, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

    public Wire Bracket(params IControlMessage[] deltas)
    {
        In(new ChangeStart());
        foreach (var delta in deltas)
        {
            switch (delta)
            {
                case VolumeChanged v:
                    In(v);
                    break;
                case MuteToggled m:
                    In(m);
                    break;
            }
        }

        return In(new ChangeEnd());
    }

    public IReadOnlyList<string> Rules => Checker.Violations.Select(v => v.Rule).ToList();

    private Wire Feed(FrameDirection direction, byte[] bytes)
    {
        var record = new FrameRecord(++_seq, _t += 1, direction, bytes, MessageCatalog.Decode(bytes));
        Session.Observe(record);
        Checker.Observe(record);
        return this;
    }
}
