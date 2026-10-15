using Auris.Contracts.Protocol;
using Auris.PodTestBench.Protocol;
using Auris.PodTestBench.Service;

namespace Auris.PodTestBench.Suite;

/// <summary>
/// The suite: what the firmware promises Service, each as a script against whatever is attached. Every assertion is on
/// the wire or in the bench's state, so a scenario means the same on a real Pod and on a Virtual Pod; what only the
/// Pod's own state can show is a probe step, skipped on hardware (<see cref="IPodProbe"/>).
/// </summary>
/// <remarks>Volumes are whole percents throughout, so the invariant checker's granularity rule needs no exemption.</remarks>
public static class PodScenarios
{
    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("handshake-introduction",
            "The Pod only answers; it is not controllable until told it is paired and available; PodName → AudioName → StateSync introduce it, with no echo (service §16.2, §16.7; pod §2.7).",
            ScenarioTarget.Any, HandshakeIntroductionAsync),
        new("injection-bracket",
            "An injection comes back as one ChangeStart → delta → ChangeEnd bracket whose value stays provisional until a StateSync confirms it (service §16.1, §16.3).",
            ScenarioTarget.Any, InjectionBracketAsync),
        new("echo-filtering",
            "A StateSync landing inside a real gesture has its volume dropped and its flags applied; the next resync confirms (pod §2.7, service §16.6).",
            ScenarioTarget.Any, EchoFilteringAsync),
        new("resync-unanswered",
            "After ChangeEnd the Pod asks once; answered, it settles; unanswered, it asks again on entering Unanswered, emits no brackets, and the next StateSync brings it back (pod §2.8).",
            ScenarioTarget.Any, ResyncUnansweredAsync),
        new("service-loss",
            "A host that stops reading leaves the Pod's frame in flight; after the stall window the Pod gives up on the session and goes silent; reading again draws one ReconnectRequest, and only a handshake revives it (service §16.5, pod §2.7).",
            ScenarioTarget.Any, ServiceLossAsync),
        new("service-stopping",
            "ServiceStopping sends the Pod to WaitingHandshake, not ServiceUnavailable; it stays silent until the next handshake (service §16.5).",
            ScenarioTarget.Any, ServiceStoppingAsync),
        new("identity-name",
            "PodName and AudioName are taken without an answer, cut to 24 bytes, empty means no name, and every handshake clears them (service §16.4, §16.7).",
            ScenarioTarget.Any, IdentityNameAsync),
        new("handshake-rejected",
            "A rejected Pod goes quiet and uncontrollable whatever follows, until a fresh HandshakeRequest (service §16.2).",
            ScenarioTarget.Any, HandshakeRejectedAsync),
        new("malformed-frames",
            "Unknown IDs and truncated frames drop the rest of their transfer and nothing else; whole frames coalesced into one transfer are all handled (service §16.1).",
            ScenarioTarget.Any, MalformedFramesAsync),
        new("duplex-load",
            "Brackets stay well-formed and the Pod stays confirmed under an external StateSync feed, Service-like resyncs and back-to-back injections; a StateSync burst ends on its last value (pod §2.9).",
            ScenarioTarget.Any, DuplexLoadAsync),
        new("loader-entry",
            "EnterLoader is acknowledged and the same serial appears in the loader; a normal reboot brings the same firmware back (pod §10.2).",
            ScenarioTarget.RealPod, LoaderEntryAsync),
        new("trial-boot-fallback",
            "A trial image that never receives a StateSync is not confirmed, and the next normal boot falls back to the slot that booted before (pod §10.5). Writes the other slot: needs firmware=<file.uf2>.",
            ScenarioTarget.RealPod, TrialBootFallbackAsync),
    ];

    /// <summary>The named scenarios in suite order, or every one when none is named.</summary>
    public static IReadOnlyList<Scenario> Select(IReadOnlyCollection<string> names)
    {
        if (names.Count == 0)
        {
            return All;
        }

        var unknown = names.Where(n => !All.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        return unknown.Count > 0
            ? throw new BenchException($"no scenario {string.Join(", ", unknown)}; the scenarios are {string.Join(", ", All.Select(s => s.Name))}")
            : All.Where(s => names.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    private static bool HasDevTools(ScenarioContext c) => c.Bench.Session.PodBuildType is PodBuildType.DevRelease or PodBuildType.Debug;

    // ---------------------------------------------------------------- the session

    private static async Task HandshakeIntroductionAsync(ScenarioContext c)
    {
        await c.SendAsync(new HandshakeRequest());
        var handshake = await c.ExpectAsync("in Handshake");
        c.Assert(handshake.Decoded.Fields["ProtocolVersion"]?.GetValue<int>() == ProtocolInfo.Version, $"the Pod speaks protocol {ProtocolInfo.Version}", handshake.Decoded.Text);
        c.Assert(handshake.Decoded.Fields.ContainsKey("BuildType"), "the Handshake carries BuildType (protocol 4)", handshake.Decoded.Text);
        await c.WaitAsync("session.phase=Active");

        c.Mark();
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("linkState=Active", "controllable=false");

        // Told nothing yet, so not controllable: "not yet told" is not "paired" (pod §2.7, availability gating).
        if (HasDevTools(c))
        {
            await c.SendAsync(new SetVolume { Volume = 3000 });
            await c.ExpectNoneAsync("in ChangeStart");
        }

        // Told it is an orphan: still not controllable.
        await c.SendAsync(ScenarioContext.Sync(2000, flags: StateSyncFlags.None));
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("controllable=false");

        var introduced = c.Bench.Cursor;
        await c.IntroduceAsync(podName: "Suite Pod");
        var order = string.Join(" ", c.Bench.Frames(introduced).Where(f => f.Direction == FrameDirection.Out).Select(f => f.Name));
        c.Assert(order == "PodName AudioName StateSync", "introduced as PodName → AudioName → StateSync", order);

        // No echo: nothing is emitted in answer to a StateSync (service §3.6).
        await c.ExpectNoneAsync("in *");
        await c.WaitAsync("session.controllable=true");
        await c.PodAsync("controllable=true", "podName=Suite Pod", "audioAlias=Suite Microphone", "volume=2000", "syncState=Confirmed");
    }

    private static async Task InjectionBracketAsync(ScenarioContext c)
    {
        await c.ConnectAsync();
        c.RequireDevTools();

        await c.SendAsync(new SetVolume { Volume = 4200 });
        await c.ExpectAsync("in ChangeEnd");
        await c.ExpectAsync("in VolumeChanged Volume=4200");
        c.Assert(c.Sequence(inboundOnly: true) == "<ChangeStart <VolumeChanged <ChangeEnd", "one bracket around one delta", c.Sequence(inboundOnly: true));
        await c.PodAsync("syncState=Pending", "volume=2000");

        await c.SendAsync(ScenarioContext.Sync(4200));
        await c.PodAsync("syncState=Confirmed", "volume=4200");
        await c.ExpectNoneAsync("in *");

        await c.SendAsync(new SetMute { Muted = 1 });
        await c.ExpectAsync("in ChangeEnd");
        await c.ExpectAsync("in MuteToggled Muted=1");
        c.Assert(c.Sequence(inboundOnly: true) == "<ChangeStart <MuteToggled <ChangeEnd", "one bracket around one toggle", c.Sequence(inboundOnly: true));

        await c.SendAsync(ScenarioContext.Sync(4200, muted: true));
        await c.PodAsync("syncState=Confirmed", "muted=true");
        await c.ExpectNoneAsync("in ResyncRequest");
    }

    private static async Task EchoFilteringAsync(ScenarioContext c)
    {
        await c.ConnectAsync(volume: 2000);

        // The helper's probe goes out on the gesture's first VolumeChanged, so it reaches the Pod mid-bracket.
        await c.StepAsync("gen", "mid-bracket probe StateSync Volume=9000", () =>
        {
            c.Service.ArmProbe(9000);
            return Task.CompletedTask;
        });
        await c.DragAsync(30, 60);
        await c.ExpectAsync("in ChangeEnd");
        var probe = await c.ExpectAsync("out StateSync Volume=9000");

        var frames = c.FramesSinceMark();
        var start = frames.FirstOrDefault(f => f.Direction == FrameDirection.In && f.Name == "ChangeStart");
        var end = frames.LastOrDefault(f => f.Direction == FrameDirection.In && f.Name == "ChangeEnd");
        c.Assert(start is not null && end is not null && probe.Seq > start.Seq && probe.Seq < end.Seq,
            "the probe went out between the gesture's ChangeStart and ChangeEnd", $"probe #{probe.Seq}, ChangeStart #{start?.Seq}, ChangeEnd #{end?.Seq}");

        // Its volume was dropped: the confirmed value is still the one before the gesture.
        await c.PodAsync("volume=2000", "controllable=true");

        var asked = c.Bench.Session.AskedVolume ?? throw new ScenarioFailedException("the gesture sent no VolumeChanged");
        await c.SendAsync(ScenarioContext.Sync(asked));
        await c.PodAsync($"volume={asked}", "syncState=Confirmed");
        await c.ExpectNoneAsync("in ResyncRequest");
    }

    private static async Task ResyncUnansweredAsync(ScenarioContext c)
    {
        await c.ConnectAsync();
        c.RequireDevTools();

        // Asked once, answered: settled, and not asked again.
        await c.SendAsync(new SetVolume { Volume = 5000 });
        await c.ExpectAsync("in ChangeEnd");
        await c.ExpectAsync("in ResyncRequest");
        await c.SendAsync(ScenarioContext.Sync(5000));
        await c.PodAsync("syncState=Confirmed", "volume=5000");
        await c.ExpectNoneAsync("in ResyncRequest");

        // Not answered: the second request fires on entering Unanswered.
        await c.SendAsync(new SetVolume { Volume = 6000 });
        await c.ExpectAsync("in ChangeEnd");
        await c.ExpectAsync("in ResyncRequest");
        await c.WaitAsync("session.resync.unanswered>=2", "session.resync.podUnansweredInferred=true");
        await c.PodAsync("syncState=Unanswered");

        // No brackets while Unanswered: there is nothing to edit from.
        await c.SendAsync(new SetVolume { Volume = 6500 });
        await c.ExpectNoneAsync("in ChangeStart");

        // Any StateSync brings it back.
        await c.SendAsync(ScenarioContext.Sync(6000));
        await c.WaitAsync("session.resync.unanswered=0");
        await c.PodAsync("syncState=Confirmed", "volume=6000");
        await c.SendAsync(new SetVolume { Volume = 7000 });
        await c.ExpectAsync("in ChangeEnd");
        await c.SendAsync(ScenarioContext.Sync(7000));
        await c.ExpectNoneAsync("in ResyncRequest");
    }

    private static async Task ServiceLossAsync(ScenarioContext c)
    {
        await c.ConnectAsync();
        c.RequireDevTools();
        var controlIn = c.Bench.Transport!.ControlIn; // ConnectAsync proved a transport is open

        await c.StepAsync("read", "stop reading Control IN", () => c.Bench.StopReadingAsync(controlIn));
        await c.SendAsync(new SetVolume { Volume = 4200 });
        await c.DelayAsync(ScenarioContext.StallVerdictMs, "the Pod's frame stays in flight past its stall window");
        await c.PodAsync("linkState=ServiceUnavailable");

        // Reading again delivers only the frame that was in flight: the verdict flushed the rest.
        c.Mark();
        await c.StepAsync("read", "read Control IN again", () =>
        {
            c.Bench.StartReading(controlIn);
            return Task.CompletedTask;
        });
        await c.ExpectAsync("in ChangeStart");
        // That late completion proves a host reads again: the Pod asks once for a fresh session (pod §2.7).
        await c.ExpectAsync("in ReconnectRequest");
        c.Mark();
        await c.ExpectNoneAsync("in *");

        // Otherwise silent until a new session.
        await c.SendAsync(new SetVolume { Volume = 4300 });
        await c.ExpectNoneAsync("in ChangeStart");

        await c.ConnectAsync();
        await c.SendAsync(new SetVolume { Volume = 4400 });
        await c.ExpectAsync("in ChangeEnd");
        await c.SendAsync(ScenarioContext.Sync(4400));
    }

    private static async Task ServiceStoppingAsync(ScenarioContext c)
    {
        await c.ConnectAsync();
        c.RequireDevTools();

        await c.SendAsync(new ServiceStopping());
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("linkState=WaitingHandshake", "controllable=false");

        await c.SendAsync(new SetVolume { Volume = 4200 });
        await c.ExpectNoneAsync("in ChangeStart");

        // A StateSync alone does not make it controllable again: only a handshake opens a session.
        await c.SendAsync(ScenarioContext.Sync(2000));
        await c.PodAsync("linkState=WaitingHandshake", "controllable=false");
        await c.SendAsync(new SetVolume { Volume = 4300 });
        await c.ExpectNoneAsync("in ChangeStart");

        await c.ConnectAsync();
        await c.SendAsync(new SetVolume { Volume = 4400 });
        await c.ExpectAsync("in ChangeEnd");
        await c.SendAsync(ScenarioContext.Sync(4400));
    }

    private static async Task IdentityNameAsync(ScenarioContext c)
    {
        await c.ConnectAsync();

        await c.SendAsync(new PodName { Name = PodNameText.FromString("Suite Pod") });
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("podName=Suite Pod");

        await c.SendAsync(new AudioName { Flow = AudioNameFlow.Render, Alias = AudioAlias.FromString("Suite Speaker") });
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("audioAlias=Suite Speaker", "audioFlow=Render", "audioIdentityKnown=true");

        // 24 bytes and no more.
        await c.SendAsync(new AudioName { Flow = AudioNameFlow.Capture, Alias = AudioAlias.FromString("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123") });
        await c.PodAsync("audioAlias=ABCDEFGHIJKLMNOPQRSTUVWX");

        // Empty is "no saved name".
        await c.SendAsync(new PodName { Name = PodNameText.FromString("") });
        await c.PodAsync("podName=");

        // A handshake is a session boundary: both names are forgotten until the next introduction.
        await c.SendAsync(new PodName { Name = PodNameText.FromString("Suite Pod") });
        await c.SendAsync(new HandshakeRequest());
        await c.ExpectAsync("in Handshake");
        await c.PodAsync("podName=", "audioIdentityKnown=false", "controllable=false");
        await c.IntroduceAsync(podName: "Suite Pod");
        await c.WaitAsync("session.controllable=true");
        await c.PodAsync("podName=Suite Pod", "audioAlias=Suite Microphone");
    }

    private static async Task HandshakeRejectedAsync(ScenarioContext c)
    {
        await c.SendAsync(new HandshakeRequest());
        await c.ExpectAsync("in Handshake");
        await c.SendAsync(new HandshakeRejected { ExpectedProtocolVersion = (ushort)(ProtocolInfo.Version + 1) });
        await c.ExpectNoneAsync("in *");
        await c.WaitAsync("session.phase=Rejected");
        await c.PodAsync("linkState=Rejected", "controllable=false");

        // Whatever follows, it stays out of the session.
        await c.SendAsync(ScenarioContext.Sync(2000));
        await c.PodAsync("linkState=Rejected", "controllable=false");
        if (HasDevTools(c))
        {
            await c.SendAsync(new SetVolume { Volume = 4200 });
            await c.ExpectNoneAsync("in ChangeStart");
        }

        await c.ConnectAsync();
        await c.PodAsync("linkState=Active", "controllable=true");
    }

    private static async Task MalformedFramesAsync(ScenarioContext c)
    {
        await c.ConnectAsync(volume: 2000);
        c.RequireDevTools();

        await c.SendRawAsync([0x7E], "an unknown Service→Pod ID");
        await c.ExpectNoneAsync("in *");

        await c.SendRawAsync([(byte)ControlMessageId.StateSync, 0x10], "a StateSync cut short");
        await c.ExpectNoneAsync("in *");
        await c.PodAsync("volume=2000");

        await c.SendRawAsync([(byte)ControlMessageId.VolumeChanged, 0x88, 0x13], "a Pod→Service ID sent to the Pod");
        await c.ExpectNoneAsync("in *");

        // Junk drops the rest of its transfer, and only that: the StateSync before it lands, the SetVolume after it does not.
        await c.SendRawAsync([.. Frame(ScenarioContext.Sync(3000)), 0x7E, .. Frame(new SetVolume { Volume = 9000 })], "StateSync, junk, SetVolume in one transfer");
        await c.PodAsync("volume=3000");
        await c.ExpectNoneAsync("in ChangeStart");

        // Whole frames coalesced into one transfer are each handled (service §16.1).
        await c.SendRawAsync([.. Frame(ScenarioContext.Sync(3000)), .. Frame(new SetVolume { Volume = 4500 })], "StateSync and SetVolume in one transfer");
        await c.ExpectAsync("in VolumeChanged Volume=4500");
        await c.ExpectAsync("in ChangeEnd");
        await c.SendAsync(ScenarioContext.Sync(4500));
        await c.PodAsync("volume=4500", "linkState=Active");
    }

    private static byte[] Frame<T>(T message)
        where T : unmanaged, IControlMessage => ControlFrame.Encode(in message);

    private static async Task DuplexLoadAsync(ScenarioContext c)
    {
        await c.ConnectAsync();
        c.RequireDevTools();

        await c.StepAsync("policy", "Service-like resync and answers; external feed every 40 ms", () =>
        {
            c.Service.Resync = ResyncPolicy.Match;
            c.Service.AnswerResyncRequests = true;
            c.Service.StartExternal(40, 100);
            return Task.CompletedTask;
        });

        for (var i = 0; i < 20; i++)
        {
            if (i % 5 == 4)
            {
                await c.SendAsync(new SetMute { Muted = (byte)(i / 5 % 2 == 0 ? 1 : 0) });
            }
            else
            {
                await c.SendAsync(new SetVolume { Volume = (ushort)(1000 + (i * 400)) });
            }

            await c.ExpectAsync("in ChangeEnd");
        }

        await c.StepAsync("gen", "external feed off", () =>
        {
            c.Service.StopExternal();
            return Task.CompletedTask;
        });
        await c.DelayAsync(ScenarioContext.QuietMs, "the last resync and answers land");
        await c.WaitAsync("session.bracket.count>=20", "session.resync.podUnansweredInferred=false", "session.controllable=true");
        await c.PodAsync("syncState=Confirmed", "controllable=true");

        // A burst: the mirror is a latest-wins mailbox, so the last value is the one that stays (pod §2.7).
        c.Mark();
        await c.StepAsync("burst", "25 StateSyncs back to back, ending on 7300", async () =>
        {
            for (var i = 0; i < 25; i++)
            {
                await c.Bench.SendAsync(ScenarioContext.Sync((ushort)(i == 24 ? 7300 : 500 + (i * 100))));
            }
        });
        await c.WaitAsync("session.synced.volume=7300");
        await c.PodAsync("volume=7300", "syncState=Confirmed");
        await c.ExpectNoneAsync("in *");
    }

    // ---------------------------------------------------------------- the loader (real Pod)

    private static async Task<string> EnterLoaderAsync(ScenarioContext c)
    {
        var serial = c.Serial;
        await c.SendAsync(new EnterLoader());
        await c.ExpectAsync("in EnterLoaderAck");
        await c.WaitAsync(TimeSpan.FromSeconds(15), $"devices.{serial}.presence=InLoader");
        return serial;
    }

    private static async Task RebootToApplicationAsync(ScenarioContext c, string serial)
    {
        var loader = c.Environment.Loader!; // checked by every caller
        await c.StepAsync("loader", "reboot into the application", () => loader.RebootAsync(serial, toLoader: false));
        await c.WaitAsync(TimeSpan.FromSeconds(20), $"devices.{serial}.presence=Running", "transport.open=true");
    }

    private static void RequireDeviceLayer(ScenarioContext c)
    {
        if (c.Environment.Watcher is null || c.Environment.Follower is null || c.Environment.Loader is null)
        {
            throw ScenarioContext.Skip("needs the USB device layer and the loader: run the bench on USB");
        }

        if (!c.Environment.Follower.AutoOpen)
        {
            throw ScenarioContext.Skip("needs the followed Pod opened whenever it runs: 'follow auto on'");
        }
    }

    private static async Task LoaderEntryAsync(ScenarioContext c)
    {
        RequireDeviceLayer(c);
        var before = (await c.ConnectAsync()).Decoded.Fields["FirmwareVersion"]?.GetValue<string>();

        var serial = await EnterLoaderAsync(c);
        var info = await c.StepAsync("loader", "info", () => c.Environment.Loader!.InfoAsync(serial));
        c.Assert(info["lastBootedPartition"] is not null, "the loader reports the partition that booted last", info.ToJsonString());

        await RebootToApplicationAsync(c, serial);
        var after = (await c.ConnectAsync()).Decoded.Fields["FirmwareVersion"]?.GetValue<string>();
        c.Assert(after == before, "the same firmware runs after the round trip", $"{before} before, {after} after");
    }

    private static async Task TrialBootFallbackAsync(ScenarioContext c)
    {
        RequireDeviceLayer(c);
        var file = c.Argument("firmware") ?? throw ScenarioContext.Skip("needs firmware=<file.uf2>: it writes the slot that did not boot last");
        var loader = c.Environment.Loader!;

        await c.ConnectAsync();
        var serial = await EnterLoaderAsync(c);
        var info = await c.StepAsync("loader", "info", () => loader.InfoAsync(serial));
        var booted = info["lastBootedPartition"]?.GetValue<int>() ?? throw new ScenarioFailedException("the loader does not report the partition that booted last");
        var target = info["partitions"]!.AsArray().Select(p => p!["index"]!.GetValue<int>()).FirstOrDefault(i => i != booted, -1);
        c.Assert(target >= 0, "there is a slot besides the one that booted last", info["partitions"]!.ToJsonString());

        // Trial-boot it, and handshake without the StateSync that would confirm it (pod §10.5).
        await c.StepAsync("loader", $"load {Path.GetFileName(file)} into partition {target} and trial-boot it", () => loader.LoadAsync(serial, file, target, execute: true, force: false));
        await c.WaitAsync(TimeSpan.FromSeconds(20), $"devices.{serial}.presence=Running", "transport.open=true");
        await c.SendAsync(new HandshakeRequest());
        await c.ExpectAsync("in Handshake");

        await EnterLoaderAsync(c);
        info = await c.StepAsync("loader", "info", () => loader.InfoAsync(serial));
        c.Assert(info["lastBootedPartition"]?.GetValue<int>() == target, $"the trial booted from partition {target}", info["lastBootedPartition"]?.ToJsonString());

        // Unconfirmed: a normal boot falls back.
        await RebootToApplicationAsync(c, serial);
        await c.ConnectAsync();
        await EnterLoaderAsync(c);
        info = await c.StepAsync("loader", "info", () => loader.InfoAsync(serial));
        c.Assert(info["lastBootedPartition"]?.GetValue<int>() == booted, $"the normal boot fell back to partition {booted}", info["lastBootedPartition"]?.ToJsonString());

        await RebootToApplicationAsync(c, serial);
        await c.ConnectAsync();
    }
}
