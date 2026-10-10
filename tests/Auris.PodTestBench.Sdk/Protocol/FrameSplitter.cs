using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Protocol;

/// <summary>
/// One USB transfer carries one or more whole frames and a frame never spans two (docs/service/16-pod-protocol.md §16.1).
/// Splits a transfer by each known message's size. Whatever cannot be split — an unknown ID, a frame cut short — is
/// returned as one last frame holding the rest of the transfer, so nothing on the wire is ever dropped from view.
/// </summary>
public static class FrameSplitter
{
    public static IReadOnlyList<byte[]> Split(ReadOnlySpan<byte> transfer)
    {
        var frames = new List<byte[]>();
        while (!transfer.IsEmpty)
        {
            var id = (ControlMessageId)transfer[0];

            // A Handshake keeps the whole rest: its fields are append-only (docs/service/16-pod-protocol.md §16.2), so
            // a longer one from a newer Pod is still one frame, and the Pod never coalesces anything with it.
            var size = id != ControlMessageId.Handshake && MessageCatalog.TryGet(id, out var info) && info.FrameSize <= transfer.Length
                ? info.FrameSize
                : transfer.Length;
            frames.Add(transfer[..size].ToArray());
            transfer = transfer[size..];
        }

        return frames;
    }
}
