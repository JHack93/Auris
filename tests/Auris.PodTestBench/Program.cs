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

// One interface, four pipes on one handle (src/Auris.Pod/CLAUDE.md §2.1/§2.3). Printed because a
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

var reader = new Thread(() => ReadLoop(device)) { IsBackground = true, Name = "PodReader" };
reader.Start();

Console.WriteLine("Sending HandshakeRequest (Service always initiates, root CLAUDE.md §16.2)...");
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
                Send(device, new StateSync { Volume = ParseVolume(parts[1]), Muted = ParseOnOff(parts[2]), Flags = flags });
                break;
            }

            case "audio-name":
            {
                var flow = parts[1].Equals("capture", StringComparison.OrdinalIgnoreCase) ? AudioNameFlow.Capture : AudioNameFlow.Render;
                var alias = string.Join(' ', parts[2..]);
                Send(device, new AudioName { Flow = flow, Alias = AudioAlias.FromString(alias) });
                break;
            }

            case "service-stopping":
                Send(device, new ServiceStopping());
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
          service-stopping
          help
          exit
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

static void ReadLoop(PodDevice device)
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
                $"Handshake: ProtocolVersion={m.ProtocolVersion}, FirmwareVersion={m.FirmwareVersion}",
            ControlMessageId.Handshake => "Handshake (malformed)",
            ControlMessageId.VolumeChanged when ControlFrame.TryDecode<VolumeChanged>(frame, out var m) =>
                $"VolumeChanged: Volume={m.Volume}",
            ControlMessageId.MuteToggled when ControlFrame.TryDecode<MuteToggled>(frame, out var m) =>
                $"MuteToggled: Muted={m.Muted}",
            ControlMessageId.ChangeStart => "ChangeStart",
            ControlMessageId.ChangeEnd => "ChangeEnd",
            _ => $"(unrecognized or malformed frame, id=0x{(byte)id:X2}, length={length})",
        };

        Console.WriteLine($"  <- {text}");

        // Real Service sends the Pod its composite Paired/AudioAvailable state immediately after
        // the handshake — the AurisPair once formed, the Orchestrator's "you are orphaned"
        // otherwise (src/Auris.Service/CLAUDE.md §6.5). The Pod emits no intent at all until it
        // arrives, so without this the bench would look like a dead device rather than a
        // correctly-gated one. Sent paired-and-available so a plain run behaves as before; use
        // `state-sync` by hand to drive the orphaned and audio-absent cases.
        if (id == ControlMessageId.Handshake)
        {
            Send(device, new StateSync
            {
                Volume = 0,
                Muted = 0,
                Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable,
            });
        }
    }
}
