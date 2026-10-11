using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Checks;
using Auris.PodTestBench.Devices;
using Auris.PodTestBench.Loader;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Service;
using Auris.PodTestBench.Shaping;
using Auris.PodTestBench.Suite;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;
using static Auris.PodTestBench.Host.CommandLine;

namespace Auris.PodTestBench.Host;

/// <summary>
/// The bench's command table: one line in, one <see cref="CommandResult"/> out, the same from the console and the
/// control pipe. Every command is a call into the SDK; nothing here decides anything about the Pod.
/// </summary>
public sealed class BenchController(PodBench bench, ServiceHelper service, DeviceWatcher? watcher, PodFollower? follower, LoaderClient loader)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    // Commands that put something on the wire. An expectation is about what follows them, so it starts where the last
    // one started — not after the last frame sent, which a policy's own answer may already have overtaken.
    private static readonly HashSet<string> SendingCommands = new(StringComparer.OrdinalIgnoreCase) { "send", "raw", "connect", "service" };

    private long _lastCommandMark;

    public const string Help = """
        Reading
          state [path]                          everything, or one part (session, transport, checks, service, …)
          trace [n]                             the last n trace entries (default 40)
          frames [n] [after=seq]                the last n frames (default 20)
          wait <path op value>… [timeout=ms]    until every condition holds; op is = != < <= > >=
          expect [in|out|any] <Message|*> [Field op value]… [timeout=ms] [after=seq|now]
                                                the first matching frame since the last sending command began
          violations [n]                        the invariant checker's findings
        Sending
          send <Message> [Field=value]…         any catalog message, through the shaper; text in quotes
          raw <hex> [pipe=0x01]                 exact bytes on an OUT pipe; on 0x01 several frames make one transfer
          connect [timeout=ms]                  HandshakeRequest, then introduce or reject as Service would
        The Service-like helper (docs/service/16-pod-protocol.md §16.4, §16.7)
          service on|off                        every policy below on (Service-like) or off (the bench sends only what it is told)
          service state <volume> <on|off> [paired] [audio-available]
          service audio-name <render|capture> <alias>
          service pod-name [name]
          service introduce                     PodName, AudioName, StateSync
          service sync                          one StateSync of the current values
          policy                                the policies as they stand
          policy connect on|off                 handshake each newly attached Pod
          policy handshake accept|off|reject [version] [delay=ms]
          policy resync match|off|diverge <delta> [flip-mute] [delay=ms]
          policy answer on|off [delay=ms]       answer ResyncRequest
          gen external <interval-ms> [step]     unsolicited StateSync feed, held during brackets
          gen external off
          gen probe <volume>                    one StateSync on the next VolumeChanged (mid-bracket)
        Transfers and USB
          read stop|start [pipe]                stop reading the Control IN pipe: the Pod's frame stays in flight
          shape <Message|*> drop|duplicate|hold|delay <ms> [count=n]
          shape list | shape remove <id> | shape clear
          control <type> <request> <value> <index> <length|hex-data>
          descriptor <type> [index] [lang]
          pipe reset|abort <pipe>
        Checks
          check on|off|reset
          check rule <name> on|off              rules: pre-handshake not-controllable delta-outside-bracket nested-bracket
                                                unmatched-end empty-bracket volume-range volume-granularity mute-repeat confirmation
        Devices (USB)
          devices                               every Pod by serial: Running, Disabled, InLoader or Absent, and held
          follow <serial|any> | follow auto on|off
                                                the Pod the bench opens by itself whenever it is running
          open [serial] | close
        Loader (docs/pod/10-firmware-update.md; through picotool, by serial)
          loader enter [timeout=ms]             EnterLoader, its ack, then the same serial in the loader
          loader info | loader partitions       each slot's image, the last booted partition; the partition table
          loader load <file.uf2> partition=<n> [noexec] [force]
                                                write and verify one slot, then trial-boot it (refuses the last booted slot)
          loader reboot [usb]                   back to the application (or to the loader)
          A trial image confirms itself on its first StateSync: 'policy handshake reject' withholds it.
        Suite (tests/Auris.PodTestBench.Suite)
          suite list                            every scenario, what it proves, and what it needs
          suite run [name…] [firmware=<file.uf2>]
                                                the named scenarios (default all) against the attached Pod, each from a
                                                clean baseline; the policies are put back afterwards. trial-boot-fallback
                                                writes the slot that did not boot last and runs only with firmware=
        shutdown | exit
        """;

    public async Task<CommandResult> ExecuteAsync(string line, CancellationToken cancellationToken)
    {
        try
        {
            var tokens = Tokenize(line);
            if (tokens.Count == 0)
            {
                return CommandResult.Success();
            }

            var command = tokens[0].ToLowerInvariant();
            tokens.RemoveAt(0);
            if (SendingCommands.Contains(command))
            {
                Interlocked.Exchange(ref _lastCommandMark, bench.Cursor);
            }

            return CommandResult.Success(await DispatchAsync(command, tokens, cancellationToken));
        }
        catch (BenchException ex)
        {
            return CommandResult.Failure(ex.Message);
        }
        catch (ArgumentOutOfRangeException)
        {
            return CommandResult.Failure("missing arguments; 'help' lists every command");
        }
    }

    private async Task<JsonNode?> DispatchAsync(string command, List<string> args, CancellationToken ct)
    {
        switch (command)
        {
            case "help":
                return Help;

            case "state":
                return args.Count == 0 ? FullState()
                    : StatePath.TryResolve(FullState(), args[0], out var part) ? part?.DeepClone()
                    : throw new BenchException($"no state at '{args[0]}'");

            case "trace":
                return new JsonArray(bench.Trace.Tail(args.Count > 0 ? (int)Number(args[0], "n") : 40)
                    .Select(e => (JsonNode?)JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(e, Json.Options))).ToArray());

            case "frames":
            {
                var options = TakeOptions(args, "after");
                var after = options.TryGetValue("after", out var a) ? Number(a, "after") : 0;
                return new JsonArray(bench.Frames(after, args.Count > 0 ? (int)Number(args[0], "n") : 20).Select(f => (JsonNode?)f.ToJson()).ToArray());
            }

            case "wait":
            {
                var timeout = Timeout(TakeOptions(args, "timeout"));
                return await bench.WaitAsync(args.Select(Condition.Parse).ToList(), timeout, ct);
            }

            case "expect":
            {
                var options = TakeOptions(args, "timeout", "after");
                var after = options.TryGetValue("after", out var a) ? (a == "now" ? bench.Cursor : Number(a, "after")) : Interlocked.Read(ref _lastCommandMark);
                var frame = await bench.ExpectAsync(FrameMatch.Parse(string.Join(' ', args)), Timeout(options), after, ct);
                return frame.ToJson();
            }

            case "violations":
            {
                var n = args.Count > 0 ? (int)Number(args[0], "n") : 50;
                return new JsonArray(bench.Checker.Violations.TakeLast(n).Select(v => (JsonNode?)v.ToJson()).ToArray());
            }

            case "send":
            {
                if (args.Count == 0)
                {
                    throw new BenchException("send <Message> [Field=value]…");
                }

                var fields = args.Skip(1).Select(Field).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                return (await bench.SendAsync(args[0], fields, ct)).ToJson();
            }

            case "raw":
            {
                var options = TakeOptions(args, "pipe");
                var transport = RequireTransport();
                var pipe = options.TryGetValue("pipe", out var p) ? (byte)Number(p, "pipe") : transport.ControlOut;
                return (await bench.SendRawAsync(pipe, Hex(string.Join("", args)), ct)).ToJson();
            }

            case "connect":
            {
                var handshake = await service.ConnectAsync(Timeout(TakeOptions(args, "timeout")), ct);
                return handshake.ToJson();
            }

            case "service":
                return await ServiceAsync(args, ct);

            case "policy":
                return Policy(args);

            case "gen":
                return Generator(args);

            case "read":
                return await ReadAsync(args);

            case "shape":
                return Shape(args);

            case "control":
            {
                var setup = new UsbSetupPacket((byte)Number(args[0], "type"), (byte)Number(args[1], "request"), (ushort)Number(args[2], "value"), (ushort)Number(args[3], "index"), 0);
                byte[]? data = null;
                if ((setup.RequestType & 0x80) != 0)
                {
                    setup = setup with { Length = (ushort)Number(args[4], "length") };
                }
                else if (args.Count > 4)
                {
                    data = Hex(args[4]);
                    setup = setup with { Length = (ushort)data.Length };
                }

                return Convert.ToHexString(await bench.ControlTransferAsync(setup, data, ct));
            }

            case "descriptor":
            {
                var type = (byte)Number(args[0], "type");
                var index = args.Count > 1 ? (byte)Number(args[1], "index") : (byte)0;
                var lang = args.Count > 2 ? (ushort)Number(args[2], "lang") : (ushort)0;
                var bytes = await bench.ControlTransferAsync(new UsbSetupPacket(0x80, 6, (ushort)((type << 8) | index), lang, 255), null, ct);
                return Convert.ToHexString(bytes);
            }

            case "pipe":
            {
                var transport = RequireTransport();
                var pipe = (byte)Number(args[1], "pipe");
                switch (args[0].ToLowerInvariant())
                {
                    case "reset":
                        await transport.ResetPipeAsync(pipe);
                        break;
                    case "abort":
                        await transport.AbortPipeAsync(pipe);
                        break;
                    default:
                        throw new BenchException("pipe reset|abort <pipe>");
                }

                bench.Trace.Write(TraceLayer.Transport, "pipe", $"{args[0]} 0x{pipe:X2}");
                return $"pipe 0x{pipe:X2} {args[0]}";
            }

            case "check":
                return Check(args);

            case "devices":
                return FullState()["devices"]?.DeepClone()
                    ?? new JsonArray(UsbPods.List().Select(p => (JsonNode?)new JsonObject { ["serial"] = p.Serial, ["path"] = p.Path }).ToArray());

            case "open":
                await RequireFollower().OpenAsync(args.Count > 0 ? args[0] : null, ct);
                return FullState()["transport"]?.DeepClone();

            case "close":
                await bench.DetachAsync();
                return "closed";

            case "follow":
            {
                var follower = RequireFollower();
                if (args[0].Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    follower.AutoOpen = OnOff(args[1], "auto");
                }
                else
                {
                    follower.Serial = args[0].Equals("any", StringComparison.OrdinalIgnoreCase) ? null : args[0].ToUpperInvariant();
                }

                bench.NotifyChanged();
                return FullState()["follow"]?.DeepClone();
            }

            case "loader":
                return await LoaderAsync(args, ct);

            case "suite":
                return await SuiteAsync(args, ct);

            default:
                throw new BenchException($"unknown command '{command}'; 'help' lists them");
        }
    }

    public JsonObject FullState() => bench.State();

    private async Task<JsonNode?> ServiceAsync(List<string> args, CancellationToken ct)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "on":
                service.EnableAll();
                break;

            case "off":
                service.DisableAll();
                break;

            case "state":
            {
                var flags = StateSyncFlags.None;
                if (args.Contains("paired", StringComparer.OrdinalIgnoreCase))
                {
                    flags |= StateSyncFlags.Paired;
                }

                if (args.Contains("audio-available", StringComparer.OrdinalIgnoreCase))
                {
                    flags |= StateSyncFlags.AudioAvailable;
                }

                var volume = Number(args[1], "volume");
                if (volume is < 0 or > ProtocolInfo.VolumeFullScale)
                {
                    throw new BenchException($"volume is 0-{ProtocolInfo.VolumeFullScale}");
                }

                await service.SetStateAsync((ushort)volume, OnOff(args[2], "mute") ? (byte)1 : (byte)0, flags, ct);
                break;
            }

            case "audio-name":
            {
                var flow = args[1].ToLowerInvariant() switch
                {
                    "capture" => AudioNameFlow.Capture,
                    "render" => AudioNameFlow.Render,
                    _ => throw new BenchException("audio-name <render|capture> <alias>"),
                };
                await service.SetAudioIdentityAsync(flow, string.Join(' ', args.Skip(2)), ct);
                break;
            }

            case "pod-name":
                await service.SetPodNameAsync(string.Join(' ', args.Skip(1)), ct);
                break;

            case "introduce":
                await service.IntroduceAsync(ct);
                break;

            case "sync":
                await service.SendStateAsync("asked", ct);
                break;

            default:
                throw new BenchException("service on|off|state|audio-name|pod-name|introduce|sync");
        }

        return service.ToJson();
    }

    private JsonNode Policy(List<string> args)
    {
        if (args.Count == 0)
        {
            return service.ToJson()["policy"]!.DeepClone();
        }

        var options = TakeOptions(args, "delay");
        var delay = options.TryGetValue("delay", out var d) ? (int)Number(d, "delay") : 0;
        switch (args[0].ToLowerInvariant())
        {
            case "connect":
                service.ConnectOnAttach = OnOff(args[1], "connect");
                break;

            case "handshake":
                service.Handshake = args[1].ToLowerInvariant() switch
                {
                    "accept" => HandshakePolicy.Accept,
                    "off" or "ignore" => HandshakePolicy.Off,
                    "reject" => HandshakePolicy.Reject,
                    _ => throw new BenchException("policy handshake accept|off|reject [version]"),
                };
                service.RejectVersion = args.Count > 2 ? (ushort)Number(args[2], "version") : ProtocolInfo.Version;
                service.HandshakeDelayMs = delay;
                break;

            case "resync":
                switch (args[1].ToLowerInvariant())
                {
                    case "off":
                        service.Resync = ResyncPolicy.Off;
                        break;
                    case "match":
                        service.Resync = ResyncPolicy.Match;
                        break;
                    case "diverge":
                        service.DivergeVolume = (int)Number(args[2], "delta");
                        service.DivergeMute = args.Contains("flip-mute", StringComparer.OrdinalIgnoreCase);
                        service.Resync = ResyncPolicy.Diverge;
                        break;
                    default:
                        throw new BenchException("policy resync match|off|diverge <delta> [flip-mute] [delay=ms]");
                }

                service.ResyncDelayMs = delay;
                break;

            case "answer":
                service.AnswerResyncRequests = OnOff(args[1], "answer");
                service.AnswerDelayMs = delay;
                break;

            default:
                throw new BenchException("policy connect|handshake|resync|answer …");
        }

        bench.Trace.Write(TraceLayer.Bench, "policy", string.Join(' ', args) + (delay > 0 ? $" delay={delay}" : ""));
        return service.ToJson()["policy"]!.DeepClone();
    }

    private JsonNode Generator(List<string> args)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "external" when args[1].Equals("off", StringComparison.OrdinalIgnoreCase):
                service.StopExternal();
                break;

            case "external":
                service.StartExternal((int)Number(args[1], "interval"), args.Count > 2 ? (int)Number(args[2], "step") : 1000);
                break;

            case "probe":
                service.ArmProbe((ushort)Number(args[1], "volume"));
                break;

            default:
                throw new BenchException("gen external <interval-ms> [step] | gen external off | gen probe <volume>");
        }

        return service.ToJson()["generators"]!.DeepClone();
    }

    private async Task<JsonNode?> ReadAsync(List<string> args)
    {
        var transport = RequireTransport();
        var pipe = args.Count > 1 ? (byte)Number(args[1], "pipe") : transport.ControlIn;
        switch (args[0].ToLowerInvariant())
        {
            case "stop":
                await bench.StopReadingAsync(pipe);
                break;
            case "start":
                bench.StartReading(pipe);
                break;
            default:
                throw new BenchException("read stop|start [pipe]");
        }

        return bench.State()["transport"]?["reading"]?.DeepClone();
    }

    private JsonNode Shape(List<string> args)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "list":
                break;

            case "remove":
                if (!bench.Shaper.Remove((int)Number(args[1], "id")))
                {
                    throw new BenchException($"no shape rule {args[1]}");
                }

                break;

            case "clear":
                if (bench.Shaper.Clear() is { } held)
                {
                    bench.Trace.Write(TraceLayer.Frame, "dropped", $"{held.Name}: was held when the rules were cleared");
                }

                break;

            default:
            {
                var options = TakeOptions(args, "count");
                int? count = options.TryGetValue("count", out var c) ? (int)Number(c, "count") : null;
                var match = args[0];
                if (match != "*")
                {
                    match = Protocol.MessageCatalog.Get(match).Name;
                }

                var rule = args[1].ToLowerInvariant() switch
                {
                    "drop" => bench.Shaper.Add(match, ShapeAction.Drop, count),
                    "duplicate" => bench.Shaper.Add(match, ShapeAction.Duplicate, count),
                    "hold" => bench.Shaper.Add(match, ShapeAction.Hold, count),
                    "delay" => bench.Shaper.Add(match, ShapeAction.Delay, count, (int)Number(args[2], "delay")),
                    _ => throw new BenchException("shape <Message|*> drop|duplicate|hold|delay <ms> [count=n]"),
                };
                bench.Trace.Write(TraceLayer.Frame, "shape", $"rule {rule.Id}: {rule.Action} {rule.Match}" + (count is null ? "" : $" x{count}"));
                break;
            }
        }

        return bench.Shaper.ToJson();
    }

    private JsonNode Check(List<string> args)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "on":
                bench.EnableChecks(true);
                break;
            case "off":
                bench.EnableChecks(false);
                break;
            case "reset":
                bench.Checker.Reset();
                break;
            case "rule":
                bench.Checker.Enable(args[1], OnOff(args[2], "rule"));
                break;
            default:
                throw new BenchException($"check on|off|reset | check rule <name> on|off; rules: {string.Join(' ', InvariantChecker.Rules)}");
        }

        return bench.State()["checks"]!.DeepClone();
    }

    private async Task<JsonNode?> LoaderAsync(List<string> args, CancellationToken ct)
    {
        var options = TakeOptions(args, "serial", "partition", "timeout");
        var serial = LoaderSerial(options.GetValueOrDefault("serial"));
        switch (args[0].ToLowerInvariant())
        {
            case "enter":
            {
                // The firmware's own way in (docs/pod/10-firmware-update.md §10.2): the ack, then the same serial in the loader.
                var cursor = bench.Cursor;
                await bench.SendAsync(new EnterLoader(), ct);
                var timeout = Timeout(options);
                var ack = await bench.ExpectAsync(FrameMatch.Parse("in EnterLoaderAck"), timeout, cursor, ct);
                await bench.WaitAsync([Condition.Parse($"devices.{serial}.presence=InLoader")], timeout, ct);
                return new JsonObject { ["ackAt"] = ack.TimeMs, ["device"] = FullState()["devices"]?[serial]?.DeepClone() };
            }

            case "info":
                return await loader.InfoAsync(serial, ct);

            case "partitions":
                return await loader.PartitionsAsync(serial, ct);

            case "load":
            {
                if (!options.TryGetValue("partition", out var partition))
                {
                    throw new BenchException("loader load <file.uf2> partition=<n> [noexec] [force]");
                }

                var flags = args.Skip(2).Select(a => a.ToLowerInvariant()).ToHashSet();
                return await loader.LoadAsync(serial, args[1], (int)Number(partition, "partition"), execute: !flags.Contains("noexec"), force: flags.Contains("force"), ct);
            }

            case "reboot":
                return await loader.RebootAsync(serial, toLoader: args.Skip(1).Any(a => a.Equals("usb", StringComparison.OrdinalIgnoreCase)), ct);

            default:
                throw new BenchException("loader enter|info|partitions|load|reboot");
        }
    }

    private async Task<JsonNode?> SuiteAsync(List<string> args, CancellationToken ct)
    {
        switch (args.Count == 0 ? "" : args[0].ToLowerInvariant())
        {
            case "list":
                return new JsonArray(PodScenarios.All.Select(s => (JsonNode?)s.ToJson()).ToArray());

            case "run":
            {
                var options = TakeOptions(args, "firmware");
                var scenarios = PodScenarios.Select(args.Skip(1).ToList());
                var environment = new SuiteEnvironment(Watcher: watcher, Follower: follower, Loader: loader, Arguments: options);
                return (await new SuiteRunner(bench, service, environment).RunAsync(scenarios, ct)).ToJson();
            }

            default:
                throw new BenchException("suite list | suite run [name…] [firmware=<file.uf2>]");
        }
    }

    /// <summary>The Pod a loader command is about: named, followed, open, or the only one in its loader.</summary>
    private string LoaderSerial(string? named)
    {
        if (named is not null)
        {
            return named.ToUpperInvariant();
        }

        if (follower?.Serial is { } followed)
        {
            return followed;
        }

        if (bench.Transport is { } transport)
        {
            return transport.Identity.Serial.ToUpperInvariant();
        }

        var inLoader = watcher?.Devices.Where(d => d.Presence == PodPresence.InLoader).ToList() ?? [];
        return inLoader.Count == 1
            ? inLoader[0].Serial
            : throw new BenchException(inLoader.Count == 0 ? "no Pod named, followed, open or in its loader" : "several Pods are in their loader; name one with serial=");
    }

    private PodFollower RequireFollower() =>
        follower ?? throw new BenchException("this bench takes Virtual Pods on the debug pipe; they connect by themselves");

    private IBenchTransport RequireTransport() => bench.Transport ?? throw new BenchException("no Pod is open");

    private static TimeSpan Timeout(Dictionary<string, string> options) =>
        options.TryGetValue("timeout", out var t) ? TimeSpan.FromMilliseconds(Number(t, "timeout")) : DefaultTimeout;

    private static KeyValuePair<string, string> Field(string token)
    {
        var eq = token.IndexOf('=');
        return eq > 0
            ? KeyValuePair.Create(token[..eq], token[(eq + 1)..])
            : throw new BenchException($"'{token}' is not Field=value");
    }
}
