using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<FrameDirection>))]
public enum FrameDirection
{
    /// <summary>Bench → Pod (what Service would send).</summary>
    Out,

    /// <summary>Pod → bench.</summary>
    In,
}

/// <summary>
/// One frame on the wire, numbered in the order the bench saw it. An outbound frame is recorded when it is handed to
/// the transport, before the write completes — the Pod can answer before the write's completion is seen, and the
/// record must not show the answer first.
/// </summary>
public sealed record FrameRecord(long Seq, double TimeMs, FrameDirection Direction, byte[] Bytes, DecodedFrame Decoded)
{
    public ControlMessageId? Id => Decoded.Id;

    public string Name => Decoded.Name;

    public JsonObject ToJson() => new()
    {
        ["seq"] = Seq,
        ["t"] = TimeMs,
        ["dir"] = Direction.ToString().ToLowerInvariant(),
        ["name"] = Name,
        ["wellFormed"] = Decoded.WellFormed,
        ["fields"] = Decoded.Fields.DeepClone(),
        ["hex"] = Convert.ToHexString(Bytes),
    };
}
