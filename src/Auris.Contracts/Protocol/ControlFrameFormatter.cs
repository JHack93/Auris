namespace Auris.Contracts.Protocol;

/// <summary>Human-readable rendering of any control-channel frame, valid or not. Shared by Virtual Pod and the Pod test bench so both describe the wire alike.</summary>
public static class ControlFrameFormatter
{
    public static string Describe(ReadOnlySpan<byte> frame)
    {
        if (!ControlFrame.TryReadId(frame, out var id))
        {
            return $"<malformed {frame.Length} bytes: {Hex(frame)}>";
        }

        var fields = id switch
        {
            ControlMessageId.HandshakeRequest => Fields<HandshakeRequest>(frame, _ => ""),
            ControlMessageId.StateSync => Fields<StateSync>(frame, m => $"Volume={m.Volume} Muted={m.Muted} Flags={m.Flags}"),
            ControlMessageId.SetVolume => Fields<SetVolume>(frame, m => $"Volume={m.Volume}"),
            ControlMessageId.SetMute => Fields<SetMute>(frame, m => $"Muted={m.Muted}"),
            ControlMessageId.HandshakeRejected => Fields<HandshakeRejected>(frame, m => $"ExpectedProtocolVersion={m.ExpectedProtocolVersion}"),
            ControlMessageId.AudioName => Fields<AudioName>(frame, m => $"Flow={m.Flow} Alias=\"{AudioAlias.ToString(in m.Alias)}\""),
            ControlMessageId.ServiceStopping => Fields<ServiceStopping>(frame, _ => ""),
            ControlMessageId.PodName => Fields<PodName>(frame, m => $"Name=\"{PodNameText.ToString(in m.Name)}\""),
            ControlMessageId.EnterLoader => Fields<EnterLoader>(frame, _ => ""),
            ControlMessageId.Handshake => Fields<Handshake>(frame, m => $"ProtocolVersion={m.ProtocolVersion} FirmwareVersion={m.FirmwareVersion} BuildType={m.BuildType}"),
            ControlMessageId.VolumeChanged => Fields<VolumeChanged>(frame, m => $"Volume={m.Volume}"),
            ControlMessageId.MuteToggled => Fields<MuteToggled>(frame, m => $"Muted={m.Muted}"),
            ControlMessageId.ChangeStart => Fields<ChangeStart>(frame, _ => ""),
            ControlMessageId.ChangeEnd => Fields<ChangeEnd>(frame, _ => ""),
            ControlMessageId.ResyncRequest => Fields<ResyncRequest>(frame, _ => ""),
            ControlMessageId.EnterLoaderAck => Fields<EnterLoaderAck>(frame, _ => ""),
            ControlMessageId.ReconnectRequest => Fields<ReconnectRequest>(frame, _ => ""),
            _ => null,
        };

        return fields switch
        {
            null => $"{id} <wrong length {frame.Length}: {Hex(frame)}>",
            "" => id.ToString(),
            _ => $"{id} {fields}",
        };
    }

    public static string Hex(ReadOnlySpan<byte> bytes) => string.Join(' ', bytes.ToArray().Select(b => b.ToString("X2")));

    private static string? Fields<T>(ReadOnlySpan<byte> frame, Func<T, string> render)
        where T : unmanaged, IControlMessage =>
        ControlFrame.TryDecode<T>(frame, out var message) ? render(message) : null;
}
