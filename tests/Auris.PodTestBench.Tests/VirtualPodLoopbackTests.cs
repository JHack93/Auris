using Auris.Contracts.Protocol;
using Auris.PodTestBench.Observation;

namespace Auris.PodTestBench.Tests;

/// <summary>
/// The whole stack against Virtual Pod's emulated firmware over a real debug pipe, in real time: the bench hosts the
/// pipe Service would, and the emulator connects to it. Each side checks the other.
/// </summary>
public sealed class VirtualPodLoopbackTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = VirtualPodRig.Timeout;

    private readonly VirtualPodRig _rig = new();

    public Task InitializeAsync() => _rig.InitializeAsync();

    public Task DisposeAsync() => _rig.DisposeAsync();

    [Fact]
    public async Task Handshake_ThenAnInjection_ComesBackAsOneWellFormedBracket()
    {
        _rig.Bench.EnableChecks(true);
        Assert.Equal("VPOD-BENCH", _rig.Bench.Transport!.Identity.Serial);

        var cursor = _rig.Bench.Cursor;
        await _rig.Bench.SendAsync(new HandshakeRequest());
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("Handshake BuildType=DevRelease"), Timeout, cursor);
        await _rig.Bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        cursor = _rig.Bench.Cursor;
        await _rig.Bench.SendAsync(new SetVolume { Volume = 4250 });
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("ChangeEnd"), Timeout, cursor);

        Assert.Equal(["SetVolume", "ChangeStart", "VolumeChanged", "ChangeEnd"], _rig.Bench.Frames(cursor).Select(f => f.Name));
        Assert.Equal(4250, _rig.Bench.Frames(cursor)[2].Decoded.Fields["Volume"]!.GetValue<int>());
        Assert.Empty(_rig.Bench.Checker.Violations);
    }

    [Fact]
    public async Task StoppingReads_StallsThePod_ToItsServiceLossVerdict_AndAHandshakeBringsItBack()
    {
        var cursor = _rig.Bench.Cursor;
        await _rig.Bench.SendAsync(new HandshakeRequest());
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await _rig.Bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        // A Service that stopped reading: the Pod's frame stays in flight and, after the stall window, it gives up on
        // the session (docs/service/16-pod-protocol.md §16.5).
        await _rig.Bench.StopReadingAsync(_rig.Bench.Transport!.ControlIn);
        await _rig.Bench.SendAsync(new SetVolume { Volume = 4200 });
        await PodLinkAsync("ServiceUnavailable");
        Assert.True(_rig.Pod.Bus.TransferInFlight);

        // Reading again delivers the frame that was in flight; only a new handshake revives the session.
        cursor = _rig.Bench.Cursor;
        _rig.Bench.StartReading(_rig.Bench.Transport.ControlIn);
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("ChangeStart"), Timeout, cursor);
        await _rig.Bench.SendAsync(new HandshakeRequest());
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await PodLinkAsync("Active");
    }

    private async Task PodLinkAsync(string state)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (_rig.Pod.Firmware?.RenderMailbox.Read()?.LinkState.ToString() == state)
            {
                reached.TrySetResult();
            }
        }

        _rig.Pod.Changed += Check;
        try
        {
            Check();
            await reached.Task.WaitAsync(Timeout);
        }
        finally
        {
            _rig.Pod.Changed -= Check;
        }
    }

    [Fact]
    public async Task AnUnconfirmedGesture_DrawsAResyncRequest()
    {
        var cursor = _rig.Bench.Cursor;
        await _rig.Bench.SendAsync(new HandshakeRequest());
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await _rig.Bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        await _rig.Bench.SendAsync(new SetMute { Muted = 1 });

        // Nobody confirms: after its grace the Pod asks (docs/service/16-pod-protocol.md §16.6).
        await _rig.Bench.ExpectAsync(FrameMatch.Parse("ResyncRequest"), Timeout, cursor);
        await _rig.Bench.WaitAsync([Condition.Parse("session.resync.unanswered>=1")], Timeout);
    }
}
