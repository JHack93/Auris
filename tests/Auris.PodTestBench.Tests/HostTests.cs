using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Host;
using Auris.PodTestBench.Service;

namespace Auris.PodTestBench.Tests;

public class HostTests
{
    [Fact]
    public void Tokenize_KeepsQuotedSpaces()
    {
        Assert.Equal(["send", "AudioName", "Flow=Capture", "Alias=Desk mic"], CommandLine.Tokenize("﻿send AudioName Flow=Capture Alias=\"Desk mic\""));
        Assert.Throws<BenchException>(() => CommandLine.Tokenize("service pod-name \"Desk"));
    }

    [Fact]
    public void Join_RequotesWhatTheShellSplitOff()
    {
        // What ctl receives after PowerShell or cmd removed the quotes.
        var line = CommandLine.Join(["send", "AudioName", "Alias=Desk mic", "two words"]);

        Assert.Equal(["send", "AudioName", "Alias=Desk mic", "two words"], CommandLine.Tokenize(line));
    }

    [Fact]
    public async Task Expect_ByDefault_StartsWhereTheLastSendingCommandStarted()
    {
        // Found live: the resync policy had already sent its StateSync after the ChangeEnd, so "after the last frame
        // sent" began past the frame being waited for.
        await using var bench = new PodBench();
        using var service = new ServiceHelper(bench);
        service.EnableAll();
        var pod = new FakeTransport
        {
            OnWrite = (p, bytes) =>
            {
                switch ((ControlMessageId)bytes[0])
                {
                    case ControlMessageId.HandshakeRequest:
                        p.Deliver(FakeTransport.Handshake());
                        break;
                    case ControlMessageId.SetVolume:
                        p.Deliver(ControlFrame.Encode(new ChangeStart()), ControlFrame.Encode(new VolumeChanged { Volume = 4200 }), ControlFrame.Encode(new ChangeEnd()));
                        break;
                }
            },
        };
        await bench.AttachAsync(pod);
        var controller = new BenchController(bench, service, watcher: null, follower: null, new Loader.LoaderClient(bench.Trace));
        Assert.True((await controller.ExecuteAsync("wait session.controllable=true", default)).Ok);

        Assert.True((await controller.ExecuteAsync("send SetVolume Volume=4200", default)).Ok);
        Assert.True((await controller.ExecuteAsync("expect out StateSync Volume=4200", default)).Ok); // the policy's resync

        var result = await controller.ExecuteAsync("expect ChangeEnd timeout=2000", default);

        Assert.True(result.Ok, result.Error);
    }

    [Fact]
    public async Task Errors_AreOneLineOfJson_WithTheReason()
    {
        await using var bench = new PodBench();
        using var service = new ServiceHelper(bench);
        var controller = new BenchController(bench, service, watcher: null, follower: null, new Loader.LoaderClient(bench.Trace));

        var result = await controller.ExecuteAsync("send Heartbeat", default);
        var json = JsonNode.Parse(result.ToJsonLine())!;

        Assert.False(json["ok"]!.GetValue<bool>());
        Assert.Contains("no message 'Heartbeat'", json["error"]!.GetValue<string>());
        Assert.Contains("missing arguments", (await controller.ExecuteAsync("policy resync", default)).Error);
        Assert.Contains("unknown command", (await controller.ExecuteAsync("frobnicate", default)).Error);
    }
}
