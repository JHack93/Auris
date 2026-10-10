using Auris.Contracts.Protocol;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Service;
using Microsoft.Extensions.Time.Testing;

namespace Auris.PodTestBench.Tests;

public class ServiceHelperTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private static async Task<(PodBench Bench, ServiceHelper Service, FakeTransport Pod, FakeTimeProvider Time)> OpenAsync(Action<ServiceHelper> configure, byte[]? handshake = null)
    {
        var time = new FakeTimeProvider();
        var bench = new PodBench(time);
        var service = new ServiceHelper(bench);
        configure(service);
        var pod = new FakeTransport
        {
            OnWrite = (p, bytes) =>
            {
                if (bytes[0] == (byte)ControlMessageId.HandshakeRequest)
                {
                    p.Deliver(handshake ?? FakeTransport.Handshake());
                }
            },
        };
        await bench.AttachAsync(pod);
        return (bench, service, pod, time);
    }

    private static async Task<IReadOnlyList<string>> SentAfterHandshake(PodBench bench, string until)
    {
        var last = await bench.ExpectAsync(FrameMatch.Parse($"out {until}"), Long, 0);
        return bench.Frames().Where(f => f.Direction == Protocol.FrameDirection.Out && f.Seq <= last.Seq).Select(f => f.Name).ToList();
    }

    [Fact]
    public async Task ServiceLike_HandshakesOnAttach_AndIntroducesInServicesOrder()
    {
        var (bench, _, _, _) = await OpenAsync(s => s.EnableAll());

        // docs/service/16-pod-protocol.md §16.7: PodName → AudioName → StateSync.
        Assert.Equal(["HandshakeRequest", "PodName", "AudioName", "StateSync"], await SentAfterHandshake(bench, "StateSync"));
        await bench.WaitAsync([Condition.Parse("session.controllable=true")], Long);
    }

    [Fact]
    public async Task AnIncompatiblePod_IsRejectedWithTheVersionTheBenchSpeaks()
    {
        var (bench, _, _, _) = await OpenAsync(s => s.EnableAll(), FakeTransport.Handshake(protocol: 3));

        var rejected = await bench.ExpectAsync(FrameMatch.Parse("out HandshakeRejected"), Long, 0);

        Assert.Equal(ProtocolInfo.Version, rejected.Decoded.Fields["ExpectedProtocolVersion"]!.GetValue<int>());
        Assert.DoesNotContain(bench.Frames(), f => f.Name == "StateSync");
    }

    [Fact]
    public async Task TheRejectPolicy_RejectsEvenACompatiblePod()
    {
        var (bench, service, _, _) = await OpenAsync(s => { s.EnableAll(); s.Handshake = HandshakePolicy.Reject; s.RejectVersion = 9; });

        var rejected = await bench.ExpectAsync(FrameMatch.Parse("out HandshakeRejected ExpectedProtocolVersion=9"), Long, 0);

        Assert.NotNull(rejected);
        await bench.WaitAsync([Condition.Parse("session.phase=Rejected")], Long);
    }

    [Fact]
    public async Task MatchResync_ConfirmsWhatTheBracketAsked()
    {
        var (bench, _, pod, _) = await OpenAsync(s => s.EnableAll());
        await bench.ExpectAsync(FrameMatch.Parse("out StateSync"), Long, 0);
        var cursor = bench.Cursor;

        pod.Deliver(ControlFrame.Encode(new ChangeStart()), ControlFrame.Encode(new VolumeChanged { Volume = 6600 }), ControlFrame.Encode(new ChangeEnd()));

        await bench.ExpectAsync(FrameMatch.Parse("out StateSync Volume=6600"), Long, cursor);
    }

    [Fact]
    public async Task DivergingResync_ConfirmsSomethingElse()
    {
        var (bench, service, pod, _) = await OpenAsync(s => { s.EnableAll(); s.Resync = ResyncPolicy.Diverge; s.DivergeVolume = -500; s.DivergeMute = true; });
        await bench.ExpectAsync(FrameMatch.Parse("out StateSync"), Long, 0);
        var cursor = bench.Cursor;

        pod.Deliver(ControlFrame.Encode(new ChangeStart()), ControlFrame.Encode(new VolumeChanged { Volume = 6600 }), ControlFrame.Encode(new MuteToggled { Muted = 1 }), ControlFrame.Encode(new ChangeEnd()));

        await bench.ExpectAsync(FrameMatch.Parse("out StateSync Volume=6100 Muted=0"), Long, cursor);
        Assert.False(bench.Checker.ExpectConfirmations);
    }

    [Fact]
    public async Task AnUnansweredRequest_GetsNothing()
    {
        var (bench, service, pod, time) = await OpenAsync(s => { s.EnableAll(); s.AnswerResyncRequests = false; });
        await bench.ExpectAsync(FrameMatch.Parse("out StateSync"), Long, 0);
        var cursor = bench.Cursor;

        pod.Deliver(ControlFrame.Encode(new ResyncRequest()));
        await bench.ExpectAsync(FrameMatch.Parse("in ResyncRequest"), Long, cursor);

        var none = bench.ExpectAsync(FrameMatch.Parse("out StateSync"), TimeSpan.FromSeconds(1), cursor);
        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<BenchTimeoutException>(() => none);
    }

    [Fact]
    public async Task TheExternalFeed_IsHeldDuringABracket_AndFoldedIntoTheResync()
    {
        var (bench, service, pod, time) = await OpenAsync(s => s.EnableAll());
        await bench.ExpectAsync(FrameMatch.Parse("out StateSync"), Long, 0);
        Assert.True(bench.Checker.ExpectConfirmations);

        pod.Deliver(ControlFrame.Encode(new ChangeStart()), ControlFrame.Encode(new VolumeChanged { Volume = 3000 }));
        await bench.WaitAsync([Condition.Parse("session.bracket.open=true"), Condition.Parse("session.asked.volume=3000")], Long);

        var cursor = bench.Cursor;
        service.StartExternal(intervalMs: 100, step: 500);
        Assert.False(bench.Checker.ExpectConfirmations); // something else moves the endpoint now
        time.Advance(TimeSpan.FromMilliseconds(100)); // the fake clock runs the tick here, synchronously
        Assert.Equal(3500, service.ToJson()["endpoint"]!["volume"]!.GetValue<int>());
        Assert.DoesNotContain(bench.Frames(cursor), f => f.Name == "StateSync");

        service.StopExternal();
        pod.Deliver(ControlFrame.Encode(new ChangeEnd()));
        await bench.ExpectAsync(FrameMatch.Parse("out StateSync Volume=3500"), Long, cursor);
    }
}
