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

    /// <summary>Handshake reply, then the unnamed PodName (docs/service/16-pod-protocol.md §16.7) and the orphan StateSync that confirm the Pod is live.</summary>
    public static async Task HandshakeAsync(this VirtualPodConnection pod, FirmwareVersion firmware = default)
    {
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version, FirmwareVersion = firmware });
        Assert.Equal("", PodNameText.ToString((await pod.NextAsync<PodName>()).Name));
        Assert.Equal(StateSyncFlags.None, (await pod.NextAsync<StateSync>()).Flags);
    }
}
