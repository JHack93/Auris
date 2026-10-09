using System.Globalization;
using Auris.Contracts.Protocol;

namespace Auris.VirtualPod;

public enum VirtualPodCommandKind
{
    Empty,
    Send,
    Status,
    Disconnect,
    Help,
}

/// <summary>One parsed console line. <see cref="Frame"/> is set only for <see cref="VirtualPodCommandKind.Send"/>.</summary>
public sealed record VirtualPodCommand(VirtualPodCommandKind Kind, byte[]? Frame = null);

/// <summary>
/// The docs/service/09-debug-bridge.md §9.1 command catalog: a literal 1:1 surface onto the Pod→Service messages, spelled like the messages they send.
/// Deliberately no convenience command and no bracket enforcement — out-of-order input is a feature, not a mistake.
/// </summary>
public static class VirtualPodCommands
{
    public static readonly IReadOnlyList<(string Usage, string Description)> Catalog =
    [
        ("Handshake <protocolVersion> <major.minor.patch> [release|devrelease|debug]",
            "Reply to HandshakeRequest (never sent automatically); the build defaults to release"),
        ("ChangeStart", "Open a change bracket"),
        ("VolumeChanged <level>", "One volume tick; level is the wire value (basis points, 0-10000)"),
        ("MuteToggled <on|off>", "Resulting mute state"),
        ("ChangeEnd", "Close the change bracket"),
        ("ResyncRequest", "Ask Service for the current state; answered with a StateSync (§16.6)"),
        ("raw <hex bytes>", "Send exactly these bytes, e.g. 'raw 82 10 27' or 'raw 821027'"),
        ("status", "What has been sent and received on this connection"),
        ("disconnect | exit", "Close the connection"),
        ("help", "This list"),
    ];

    public static bool TryParse(string? line, out VirtualPodCommand command, out string? error)
    {
        command = new VirtualPodCommand(VirtualPodCommandKind.Empty);
        error = null;
        // A byte-order mark leads the first line when a UTF-8 script is piped in.
        var parts = (line ?? "").TrimStart('﻿').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return true;
        }

        var args = parts[1..];
        switch (parts[0].ToLowerInvariant())
        {
            case "handshake":
                if (args.Length is not (2 or 3) || !TryParseUInt16(args[0], out var protocol) || !TryParseFirmware(args[1], out var firmware)
                    || !TryParseBuildType(args.Length == 3 ? args[2] : "release", out var buildType))
                {
                    return Fail("usage: Handshake <protocolVersion> <major.minor.patch> [release|devrelease|debug]", out error);
                }

                return Send(new Handshake { ProtocolVersion = protocol, FirmwareVersion = firmware, BuildType = buildType }, args, args.Length,
                    out command, out error);

            case "changestart":
                return Send(new ChangeStart(), args, 0, out command, out error);

            case "changeend":
                return Send(new ChangeEnd(), args, 0, out command, out error);

            case "resyncrequest":
                return Send(new ResyncRequest(), args, 0, out command, out error);

            case "volumechanged":
                if (args.Length != 1 || !TryParseUInt16(args[0], out var level))
                {
                    return Fail("usage: VolumeChanged <level 0-65535>", out error);
                }

                return Send(new VolumeChanged { Volume = level }, args, 1, out command, out error);

            case "mutetoggled":
                if (args.Length != 1 || args[0].ToLowerInvariant() is not ("on" or "off"))
                {
                    return Fail("usage: MuteToggled <on|off>", out error);
                }

                return Send(new MuteToggled { Muted = args[0].Equals("on", StringComparison.OrdinalIgnoreCase) ? (byte)1 : (byte)0 }, args, 1, out command, out error);

            case "raw":
                if (!TryParseHex(string.Concat(args), out var bytes))
                {
                    return Fail("usage: raw <hex bytes>", out error);
                }

                command = new VirtualPodCommand(VirtualPodCommandKind.Send, bytes);
                return true;

            case "status":
                command = new VirtualPodCommand(VirtualPodCommandKind.Status);
                return true;

            case "disconnect" or "exit":
                command = new VirtualPodCommand(VirtualPodCommandKind.Disconnect);
                return true;

            case "help":
                command = new VirtualPodCommand(VirtualPodCommandKind.Help);
                return true;

            default:
                return Fail($"unknown command '{parts[0]}' (try 'help')", out error);
        }
    }

    private static bool TryParseBuildType(string text, out PodBuildType buildType) =>
        Enum.TryParse(text, ignoreCase: true, out buildType) && Enum.IsDefined(buildType) && !char.IsDigit(text[0]);

    private static bool Send<T>(T message, string[] args, int expectedArgs, out VirtualPodCommand command, out string? error)
        where T : unmanaged, IControlMessage
    {
        command = new VirtualPodCommand(VirtualPodCommandKind.Empty);
        if (args.Length != expectedArgs)
        {
            return Fail($"{T.Id} takes {expectedArgs} argument(s)", out error);
        }

        error = null;
        command = new VirtualPodCommand(VirtualPodCommandKind.Send, ControlFrame.Encode(in message));
        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static bool TryParseUInt16(string text, out ushort value) =>
        ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool TryParseFirmware(string text, out FirmwareVersion version)
    {
        version = default;
        var parts = text.Split('.');
        if (parts.Length != 3
            || !byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        version = new FirmwareVersion(major, minor, patch);
        return true;
    }

    private static bool TryParseHex(string text, out byte[] bytes)
    {
        text = text.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Replace(",", "");
        bytes = [];
        if (text.Length == 0 || text.Length % 2 != 0)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(text);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
