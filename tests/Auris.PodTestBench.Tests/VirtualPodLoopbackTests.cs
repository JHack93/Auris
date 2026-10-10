using Auris.Contracts.Protocol;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Transport;
using Auris.VirtualPod;
using Auris.VirtualPod.Firmware.Board;

namespace Auris.PodTestBench.Tests;

/// <summary>
/// The whole stack against Virtual Pod's emulated firmware over a real debug pipe, in real time: the bench hosts the
/// pipe Service would, and the emulator connects to it. Each side checks the other.
/// </summary>
public sealed class VirtualPodLoopbackTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _base = $"Auris.PodTestBench.Test.{Guid.NewGuid():N}";
    private readonly PodBench _bench = new();
    private DebugPipeHost? _host;
    private VirtualPodDevice? _pod;

    public async Task InitializeAsync()
    {
        _host = new DebugPipeHost(_base);
        var accept = _host.AcceptAsync(CancellationToken.None);

        var identity = PodIdentityInfo.Default("VPOD-BENCH");
        _pod = new VirtualPodDevice(identity, new PodIdentity(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, identity.Serial), _base, new RamPodFlash(), new TraceHub(null));
        _pod.PowerOn();

        await _bench.AttachAsync(await accept.WaitAsync(Timeout));
    }

    public async Task DisposeAsync()
    {
        await _bench.DisposeAsync();
        if (_pod is not null)
        {
            await _pod.DisposeAsync();
        }

        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Handshake_ThenAnInjection_ComesBackAsOneWellFormedBracket()
    {
        _bench.EnableChecks(true);
        Assert.Equal("VPOD-BENCH", _bench.Transport!.Identity.Serial);

        var cursor = _bench.Cursor;
        await _bench.SendAsync(new HandshakeRequest());
        await _bench.ExpectAsync(FrameMatch.Parse("Handshake BuildType=DevRelease"), Timeout, cursor);
        await _bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        cursor = _bench.Cursor;
        await _bench.SendAsync(new SetVolume { Volume = 4250 });
        await _bench.ExpectAsync(FrameMatch.Parse("ChangeEnd"), Timeout, cursor);

        Assert.Equal(["SetVolume", "ChangeStart", "VolumeChanged", "ChangeEnd"], _bench.Frames(cursor).Select(f => f.Name));
        Assert.Equal(4250, _bench.Frames(cursor)[2].Decoded.Fields["Volume"]!.GetValue<int>());
        Assert.Empty(_bench.Checker.Violations);
    }

    [Fact]
    public async Task StoppingReads_StallsThePod_ToItsServiceLossVerdict_AndAHandshakeBringsItBack()
    {
        var cursor = _bench.Cursor;
        await _bench.SendAsync(new HandshakeRequest());
        await _bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await _bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        // A Service that stopped reading: the Pod's frame stays in flight and, after the stall window, it gives up on
        // the session (docs/service/16-pod-protocol.md §16.5).
        await _bench.StopReadingAsync(_bench.Transport!.ControlIn);
        await _bench.SendAsync(new SetVolume { Volume = 4200 });
        await PodLinkAsync("ServiceUnavailable");
        Assert.True(_pod!.Bus.TransferInFlight);

        // Reading again delivers the frame that was in flight; only a new handshake revives the session.
        cursor = _bench.Cursor;
        _bench.StartReading(_bench.Transport.ControlIn);
        await _bench.ExpectAsync(FrameMatch.Parse("ChangeStart"), Timeout, cursor);
        await _bench.SendAsync(new HandshakeRequest());
        await _bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await PodLinkAsync("Active");
    }

    private async Task PodLinkAsync(string state)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (_pod!.Firmware?.RenderMailbox.Read()?.LinkState.ToString() == state)
            {
                reached.TrySetResult();
            }
        }

        _pod!.Changed += Check;
        try
        {
            Check();
            await reached.Task.WaitAsync(Timeout);
        }
        finally
        {
            _pod.Changed -= Check;
        }
    }

    [Fact]
    public async Task AnUnconfirmedGesture_DrawsAResyncRequest()
    {
        var cursor = _bench.Cursor;
        await _bench.SendAsync(new HandshakeRequest());
        await _bench.ExpectAsync(FrameMatch.Parse("Handshake"), Timeout, cursor);
        await _bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        await _bench.SendAsync(new SetMute { Muted = 1 });

        // Nobody confirms: after its grace the Pod asks (docs/service/16-pod-protocol.md §16.6).
        await _bench.ExpectAsync(FrameMatch.Parse("ResyncRequest"), Timeout, cursor);
        await _bench.WaitAsync([Condition.Parse("session.resync.unanswered>=1")], Timeout);
    }
}
