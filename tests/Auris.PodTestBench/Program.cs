// Auris Pod test bench: plays Service's side of the control channel against real hardware over
// WinUSB, to confirm the USB/multicore/protocol architecture end to end (root CLAUDE.md session
// that scoped the first Pod firmware draft). Mirror image of tools/debug/Auris.VirtualPod: that
// one simulates a Pod for Service; this one simulates Service for a real Pod.

using Auris.Contracts.Protocol;
using Auris.PodTestBench;

// Stamped and flushed per line — see TimestampedWriter for why neither can be left to the caller.
Console.SetOut(new TimestampedWriter(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true }));

Console.WriteLine("Auris Pod test bench");

var paths = PodDevice.FindDevicePaths();
if (paths.Count == 0)
{
    Console.WriteLine("No Auris Pod found (looking for DeviceInterfaceGuid " +
                       $"{PodIdentityPolicy.DeviceInterfaceGuid}). Plug it in and rerun.");
    return 1;
}

if (paths.Count > 1)
{
    Console.WriteLine($"Warning: {paths.Count} Auris Pods found; using the first one. Multi-Pod selection isn't implemented here.");
}

using var device = PodDevice.Open(paths[0]);
Console.WriteLine($"Opened Pod: VID 0x{device.Identity.VendorId:X4}, PID 0x{device.Identity.ProductId:X4}, serial {device.Identity.Serial}");

// One interface, four pipes on one handle (docs/pod/02-usb-transport.md §2.1/§2.3). Printed because a
// wrong count here localises a fault to the descriptor set immediately, before any protocol
// traffic muddies the picture.
Console.WriteLine($"Pipes ({device.Pipes.Count}):");
foreach (var pipe in device.Pipes)
{
    Console.WriteLine($"  {pipe}");
}

if (device.Pipes.Count != 4)
{
    Console.WriteLine("  Warning: expected 4 pipes (Interrupt 0x01/0x81 Control, Bulk 0x02/0x82 Data).");
}

Console.WriteLine($"Control channel: OUT 0x{device.ControlPipeOut:X2}, IN 0x{device.ControlPipeIn:X2}");

// Service's own behaviour — the unsolicited feed and the post-ChangeEnd resync. Without it the
// bench only ever speaks when a human types, which is half-duplex by construction.
// Catches the failures Phase 5 is actually looking for. A sustained-load run produces frames
// faster than anyone can read them, so a dropped one has to break an equation rather than catch an
// eye - see InvariantChecker.
var checker = new InvariantChecker();
var service = new ServiceSimulator(device)
{
    Checker = checker,
    RejectHandshake = args.Contains("--reject-handshake", StringComparer.OrdinalIgnoreCase),
};

var reader = new Thread(() => ReadLoop(device, service, checker)) { IsBackground = true, Name = "PodReader" };
reader.Start();

Console.WriteLine("Sending HandshakeRequest (Service always initiates, docs/service/16-pod-protocol.md §16.2)...");
Send(device, new HandshakeRequest());

PrintHelp();

while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null)
    {
        break;
    }

    // A driver writing UTF-8 to stdin puts a byte-order mark before the very first command, which
    // otherwise becomes part of its name and rejects it. Costs a character to tolerate, and cost
    // three test runs to notice.
    line = line.Trim().TrimStart('﻿').Trim();
    if (line.Length == 0)
    {
        continue;
    }

    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    try
    {
        switch (parts[0].ToLowerInvariant())
        {
            case "help":
                PrintHelp();
                break;

            case "exit":
            case "quit":
                return 0;

            case "handshake-request":
                Send(device, new HandshakeRequest());
                break;

            case "handshake-reject":
                Send(device, new HandshakeRejected { ExpectedProtocolVersion = ushort.Parse(parts[1]) });
                break;

            case "set-volume":
                Send(device, new SetVolume { Volume = ParseVolume(parts[1]) });
                break;

            case "set-mute":
                Send(device, new SetMute { Muted = ParseOnOff(parts[1]) });
                break;

            case "state-sync":
            {
                var flags = StateSyncFlags.None;
                if (parts.Contains("paired", StringComparer.OrdinalIgnoreCase))
                {
                    flags |= StateSyncFlags.Paired;
                }
                if (parts.Contains("audio-available", StringComparer.OrdinalIgnoreCase))
                {
                    flags |= StateSyncFlags.AudioAvailable;
                }
                // Routed through the simulator, not sent raw, so a hand-typed sync moves the same
                // authoritative value the generators read from — otherwise the next resync would
                // silently revert it.
                service.SetState(ParseVolume(parts[1]), ParseOnOff(parts[2]), flags);
                break;
            }

            case "resync":
                service.ResyncEnabled = ParseOnOff(parts[1]) == 1;
                Console.WriteLine($"  [gen-B] post-ChangeEnd resync {(service.ResyncEnabled ? "on" : "off")}");
                break;

            case "answer-resync":
                service.AnswerResync = ParseOnOff(parts[1]) == 1;
                Console.WriteLine($"  [gen-B] direct ResyncRequest {(service.AnswerResync ? "answered" : "IGNORED")}");
                break;

            case "mid-bracket-probe":
                service.ArmMidBracketProbe(ParseVolume(parts[1]));
                Console.WriteLine($"  [probe] armed: raw StateSync Volume={parts[1]} on the next delta");
                break;

            case "resync-delay":
                service.SetResyncDelay(int.Parse(parts[1]));
                Console.WriteLine($"  [gen-B] resync delayed by {parts[1]}ms");
                break;

            case "diverge":
                if (parts[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    service.SetDivergence(0, false);
                    Console.WriteLine("  [gen-B] divergence off - resync confirms what the Pod asked");
                }
                else
                {
                    var delta = int.Parse(parts[1]);
                    var flip = parts.Length > 2 && parts[2].Equals("flip-mute", StringComparison.OrdinalIgnoreCase);
                    service.SetDivergence(delta, flip);
                    Console.WriteLine($"  [gen-B] divergence: volume {delta:+#;-#;0}{(flip ? ", mute flipped" : "")}");
                }
                break;

            case "external":
                if (parts[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    service.StopExternalFeed();
                    Console.WriteLine("  [gen-A] external feed off");
                }
                else
                {
                    service.StartExternalFeed(int.Parse(parts[1]), parts.Length > 2 ? int.Parse(parts[2]) : 1000);
                }
                break;

            case "stats":
                checker.PrintReport();
                break;

            case "invariants":
                if (parts[1].Equals("reset", StringComparison.OrdinalIgnoreCase))
                {
                    // Re-bases the value rules without discarding the run: used right after a
                    // deliberate disturbance, so what follows is judged from where things now are.
                    checker.Resync();
                    Console.WriteLine("  [inv] value tracking re-based on the next frames");
                }
                else
                {
                    checker.ContinuityEnabled = ParseOnOff(parts[1]) == 1;
                    Console.WriteLine($"  [inv] continuity rules {(checker.ContinuityEnabled ? "on" : "SUSPENDED")} (structural rules always on)");
                }
                break;

            case "audio-name":
            {
                var flow = parts[1].Equals("capture", StringComparison.OrdinalIgnoreCase) ? AudioNameFlow.Capture : AudioNameFlow.Render;
                var alias = string.Join(' ', parts[2..]);
                // Routed through the simulator for the same reason state-sync is: a raw send left
                // the simulator unaware, so the name silently reverted at the next handshake and
                // was never sent on the triggers real Service uses (docs/service/16-pod-protocol.md §16.4).
                service.SetAudioIdentity(flow, alias);
                break;
            }

            case "pod-name":
                // Empty (no argument) is the unnamed Pod, which shows its own default (docs/service/16-pod-protocol.md §16.7).
                service.SetPodName(string.Join(' ', parts[1..]));
                break;

            case "service-stopping":
                Send(device, new ServiceStopping());
                break;

            case "enter-loader":
                // The Pod shows its updating screen, answers EnterLoaderAck and reboots into the
                // boot ROM's loader (docs/pod/10-firmware-update.md §10.2) - this bench loses it there.
                Send(device, new EnterLoader());
                break;

            default:
                Console.WriteLine($"Unknown command '{parts[0]}'. Type 'help'.");
                break;
        }
    }
    catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException)
    {
        Console.WriteLine($"Bad arguments: {ex.Message}. Type 'help'.");
    }
}

return 0;

static void PrintHelp()
{
    Console.WriteLine("""
        Commands (Service -> Pod):
          handshake-request
          handshake-reject <expected-protocol-version>
          set-volume <0-10000>
          set-mute <on|off>
          state-sync <0-10000> <on|off> [paired] [audio-available]
          audio-name <render|capture> <alias text>
                                          remembered, and resent on every AudioName trigger (§16.4)
          pod-name [name text]            remembered, sent now and ahead of every post-handshake sync (§16.7);
                                          no text = unnamed
          service-stopping
          enter-loader                    updating screen, ack, reboot into the boot ROM's loader (§10.2)
          help
          exit
        Service behaviour (generators):
          resync <on|off>                 one authoritative StateSync after each ChangeEnd (gen-B)
          diverge <delta> [flip-mute]     confirm something other than what the Pod asked
          diverge off                     confirm exactly what the Pod asked
          external <interval-ms> [step]   unsolicited StateSync feed, quiet during brackets (gen-A)
          external off
          answer-resync <on|off>          whether a direct ResyncRequest gets an answer at all
        Invariant checking (the bench half of observability; violations print as they happen):
          stats                           counters, timings and every violation so far
          invariants <on|off>             value-continuity rules; structural ones are always on
          invariants reset                re-base value tracking after a deliberate disturbance
        Incoming Pod -> Service traffic (Handshake, the simulated ChangeStart/VolumeChanged/
        MuteToggled/ChangeEnd brackets) prints automatically as it arrives.
        """);
}

static ushort ParseVolume(string text)
{
    var value = ushort.Parse(text);
    if (value > ProtocolInfo.VolumeFullScale)
    {
        throw new FormatException($"volume must be 0-{ProtocolInfo.VolumeFullScale}");
    }
    return value;
}

static byte ParseOnOff(string text) => text.Equals("on", StringComparison.OrdinalIgnoreCase) ? (byte)1 : (byte)0;

static void Send<T>(PodDevice device, in T message) where T : unmanaged, IControlMessage
{
    device.WriteFrame(ControlFrame.Encode(in message));
    Console.WriteLine($"  -> {T.Id}");
}

static void ReadLoop(PodDevice device, ServiceSimulator service, InvariantChecker checker)
{
    Span<byte> buffer = new byte[ProtocolInfo.MaxFrameSize];
    while (true)
    {
        int length;
        try
        {
            length = device.ReadFrame(buffer);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[reader] stopped: {ex.Message}");
            return;
        }

        if (length == 0 || !ControlFrame.TryReadId(buffer[..length], out var id))
        {
            continue;
        }

        var frame = buffer[..length];
        var text = id switch
        {
            ControlMessageId.Handshake when ControlFrame.TryDecode<Handshake>(frame, out var m) =>
                $"Handshake: ProtocolVersion={m.ProtocolVersion}, FirmwareVersion={m.FirmwareVersion}, BuildType={m.BuildType}",
            ControlMessageId.Handshake => "Handshake (malformed)",
            ControlMessageId.VolumeChanged when ControlFrame.TryDecode<VolumeChanged>(frame, out var m) =>
                $"VolumeChanged: Volume={m.Volume}",
            ControlMessageId.MuteToggled when ControlFrame.TryDecode<MuteToggled>(frame, out var m) =>
                $"MuteToggled: Muted={m.Muted}",
            ControlMessageId.ChangeStart => "ChangeStart",
            ControlMessageId.ResyncRequest => "ResyncRequest",
            ControlMessageId.ChangeEnd => "ChangeEnd",
            ControlMessageId.EnterLoaderAck => "EnterLoaderAck",
            _ => $"(unrecognized or malformed frame, id=0x{(byte)id:X2}, length={length})",
        };

        Console.WriteLine($"  <- {text}");

        // Checked before the simulator reacts, so a violation is printed next to the frame that
        // caused it rather than after whatever answer that frame provoked.
        checker.OnPodFrame(id, frame);
        service.OnPodFrame(id, frame);
    }
}
