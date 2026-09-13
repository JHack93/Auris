using Auris.Contracts.Protocol;
using Auris.VirtualPod.Client;

namespace Auris.Service.Tests.DebugBridge;

internal static class VirtualPodTestExtensions
{
    public static async Task<ReceivedFrame> NextFrameAsync(this VirtualPodConnection pod, TimeSpan? timeout = null) =>
        await pod.Frames.ReadAsync().AsTask().WaitAsync(timeout ?? TimeSpan.FromSeconds(5));

    /// <summary>Strict: the very next frame must be a <typeparamref name="T"/> — sequence assertions depend on it.</summary>
    public static async Task<T> NextAsync<T>(this VirtualPodConnection pod)
        where T : unmanaged, IControlMessage
    {
        var frame = await pod.NextFrameAsync();
        Assert.True(frame.TryDecode<T>(out var message), $"Expected {T.Id}, received {frame}.");
        return message;
    }

    /// <summary>Handshake reply plus the orphan StateSync that confirms the Pod is live.</summary>
    public static async Task HandshakeAsync(this VirtualPodConnection pod, FirmwareVersion firmware = default)
    {
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version, FirmwareVersion = firmware });
        Assert.Equal(StateSyncFlags.None, (await pod.NextAsync<StateSync>()).Flags);
    }
}
