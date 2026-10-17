using Auris.Contracts.Protocol;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Shaping;
using Microsoft.Extensions.Time.Testing;

namespace Auris.PodTestBench.Tests;

public class PodBenchTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private static async Task<(PodBench Bench, FakeTransport Pod, FakeTimeProvider Time)> OpenAsync(bool answerHandshake = true)
    {
        var time = new FakeTimeProvider();
        var bench = new PodBench(time);
        var pod = new FakeTransport();
        if (answerHandshake)
        {
            pod.OnWrite = (p, bytes) =>
            {
                if (bytes[0] == (byte)ControlMessageId.HandshakeRequest)
                {
                    p.Deliver(FakeTransport.Handshake());
                }
            };
        }

        await bench.AttachAsync(pod);
        return (bench, pod, time);
    }

    [Fact]
    public async Task SendThenExpect_FromTheCursor_CatchesAFastAnswer()
    {
        var (bench, _, _) = await OpenAsync();

        var cursor = bench.Cursor;
        await bench.SendAsync(new HandshakeRequest());
        var answer = await bench.ExpectAsync(FrameMatch.Parse("Handshake ProtocolVersion=7"), Long, cursor);

        Assert.Equal("Handshake", answer.Name);
        await bench.WaitAsync([Condition.Parse("session.phase=Active"), Condition.Parse("session.pod.build=DevRelease")], Long);
    }

    [Fact]
    public async Task TheOutboundRecord_PrecedesTheAnswer()
    {
        var (bench, _, _) = await OpenAsync();
        var cursor = bench.Cursor;

        await bench.SendAsync("HandshakeRequest");
        await bench.ExpectAsync(FrameMatch.Parse("Handshake"), Long, cursor);

        Assert.Equal(["HandshakeRequest", "Handshake"], bench.Frames(cursor).Select(f => f.Name));
    }

    [Fact]
    public async Task AWaitThatTimesOut_SaysWhatWasThere()
    {
        var (bench, _, time) = await OpenAsync(answerHandshake: false);
        await bench.SendAsync(new HandshakeRequest());

        var wait = bench.WaitAsync([Condition.Parse("session.phase=Active")], TimeSpan.FromSeconds(3));
        time.Advance(TimeSpan.FromSeconds(3));
        var error = await Assert.ThrowsAsync<BenchTimeoutException>(() => wait);

        Assert.Contains("session.phase=Active (is Requested)", error.Message);
    }

    [Fact]
    public async Task AnExpectationThatTimesOut_ListsTheFramesSeen()
    {
        var (bench, pod, time) = await OpenAsync();
        var cursor = bench.Cursor;
        await bench.SendAsync(new HandshakeRequest());
        await bench.ExpectAsync(FrameMatch.Parse("Handshake"), Long, cursor);

        var expect = bench.ExpectAsync(FrameMatch.Parse("ResyncRequest"), TimeSpan.FromSeconds(1), cursor);
        time.Advance(TimeSpan.FromSeconds(1));
        var error = await Assert.ThrowsAsync<BenchTimeoutException>(() => expect);

        Assert.Contains("out HandshakeRequest", error.Message);
        Assert.Contains("in Handshake", error.Message);
    }

    [Fact]
    public async Task StopReading_LeavesNoReadPending_AndNothingIsRecordedUntilReadingResumes()
    {
        var (bench, pod, _) = await OpenAsync(answerHandshake: false);
        await bench.WaitAsync([Condition.Parse("transport.readingControl=true")], Long);

        await bench.StopReadingAsync(pod.ControlIn);
        Assert.False(pod.ReadPending);
        pod.Deliver(ControlFrame.Encode(new ChangeStart()));
        Assert.Equal(0, bench.Cursor);

        var cursor = bench.Cursor;
        bench.StartReading(pod.ControlIn);
        var frame = await bench.ExpectAsync(FrameMatch.Parse("ChangeStart"), Long, cursor);
        Assert.Equal(1, frame.Seq);
    }

    [Fact]
    public async Task ACoalescedInboundTransfer_IsRecordedAsItsFrames()
    {
        var (bench, pod, _) = await OpenAsync();
        var cursor = bench.Cursor;

        pod.Deliver([.. ControlFrame.Encode(new ChangeStart()), .. ControlFrame.Encode(new VolumeChanged { Volume = 900 }), .. ControlFrame.Encode(new ChangeEnd())]);
        await bench.ExpectAsync(FrameMatch.Parse("ChangeEnd"), Long, cursor);

        Assert.Equal(["ChangeStart", "VolumeChanged", "ChangeEnd"], bench.Frames(cursor).Select(f => f.Name));
    }

    [Fact]
    public async Task ADelayedSend_ReturnsAfterTheDelay_AndThenIsOnTheWire()
    {
        var (bench, pod, time) = await OpenAsync(answerHandshake: false);
        bench.Shaper.Add("StateSync", ShapeAction.Delay, count: 1, delayMs: 400);

        var send = bench.SendAsync("StateSync", new Dictionary<string, string> { ["Volume"] = "100" });
        Assert.False(send.IsCompleted);
        Assert.Empty(pod.Written);

        time.Advance(TimeSpan.FromMilliseconds(400));
        var result = await send;

        Assert.Equal("delayed", result.Status);
        Assert.Single(pod.Written);
    }

    [Fact]
    public async Task ADroppedSend_NeverReachesTheWire_AndSaysSo()
    {
        var (bench, pod, _) = await OpenAsync(answerHandshake: false);
        bench.Shaper.Add("*", ShapeAction.Drop, count: 1);

        var result = await bench.SendAsync(new ServiceStopping());

        Assert.Equal("dropped", result.Status);
        Assert.Empty(pod.Written);
        Assert.Equal(0, bench.Cursor);
    }

    [Fact]
    public async Task ARawSend_IsExactlyTheBytes_AndBypassesTheShaper()
    {
        var (bench, pod, _) = await OpenAsync(answerHandshake: false);
        bench.Shaper.Add("*", ShapeAction.Drop, count: null);

        await bench.SendRawAsync(pod.ControlOut, [0x02, 0x10]);

        Assert.Equal([0x02, 0x10], Assert.Single(pod.Written).Bytes);
        Assert.False(Assert.Single(bench.Frames()).Decoded.WellFormed);
    }

    [Fact]
    public async Task CoalescedSend_IsOneTransfer_RecordedAsItsFrames()
    {
        var (bench, pod, _) = await OpenAsync(answerHandshake: false);

        var result = await bench.SendCoalescedAsync([ControlFrame.Encode(new PodName()), ControlFrame.Encode(new StateSync { Volume = 5 })]);

        Assert.Single(pod.Written);
        Assert.Equal(["PodName", "StateSync"], result.Frames.Select(f => f.Name));
    }

    [Fact]
    public async Task WhenThePodGoesAway_TheStateSaysSo_AndASendExplains()
    {
        var (bench, pod, _) = await OpenAsync();

        pod.Close();
        await bench.WaitAsync([Condition.Parse("transport.open=false")], Long);

        var error = await Assert.ThrowsAsync<BenchException>(() => bench.SendAsync(new HandshakeRequest()));
        Assert.Contains("no Pod is open", error.Message);
        Assert.Equal("Closed", bench.State()["session"]!["phase"]!.GetValue<string>());
    }

    [Fact]
    public async Task ChecksSwitchedOnMidSession_StartFromTheSession()
    {
        var (bench, pod, _) = await OpenAsync();
        var cursor = bench.Cursor;
        await bench.SendAsync(new HandshakeRequest());
        await bench.ExpectAsync(FrameMatch.Parse("Handshake"), Long, cursor);
        await bench.SendAsync(new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        bench.EnableChecks(true);
        pod.Deliver(ControlFrame.Encode(new ChangeStart()), ControlFrame.Encode(new VolumeChanged { Volume = 2100 }), ControlFrame.Encode(new ChangeEnd()));
        await bench.WaitAsync([Condition.Parse("checks.brackets=1")], Long);

        Assert.Empty(bench.Checker.Violations);
    }
}
