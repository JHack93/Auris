using System.Buffers.Binary;
using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/tunable_set.c: the adopted table, a TunablesSet's parse and adoption, and the TunablesEcho payload.
/// Absent tunables return to their defaults; values are clamped to the contract's range; a malformed set, a duplicate
/// key or a bad CRC changes nothing; an unknown key or a wrong type is skipped and reported. The C file explains each
/// rule. Core 0 only.
/// </summary>
public sealed class TunableSet
{
    private readonly Tunables _link;
    private readonly InputTunables _input;
    private readonly Dictionary<TunableKey, long> _adopted = [];
    private readonly List<(ushort Key, byte Type, TunableRejectReason Reason)> _rejected = [];

    public TunableSet(Tunables link, InputTunables input)
    {
        _link = link;
        _input = input;
        foreach (var d in TunableCatalog.All)
        {
            _adopted[d.Key] = d.Default;
        }

        PushToOwners();
    }

    /// <summary>The adopted table, in catalog order.</summary>
    public IReadOnlyDictionary<TunableKey, long> Adopted => _adopted;

    /// <summary><c>tunable_set_apply</c>.</summary>
    public BulkStatus Apply(ReadOnlySpan<byte> payload)
    {
        _rejected.Clear();
        var next = TunableCatalog.All.ToDictionary(d => d.Key, d => d.Default);
        var seen = new HashSet<TunableKey>();
        var rejected = new List<(ushort, byte, TunableRejectReason)>();

        var offset = 0;
        while (offset < payload.Length)
        {
            if (payload.Length - offset < BulkCodec.EntryOverhead)
            {
                return BulkStatus.Malformed;
            }

            var key = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
            var type = (TunableType)payload[offset + 2];
            var size = TunableCatalog.SizeOf(type);
            if (size == 0 || payload.Length - offset - BulkCodec.EntryOverhead < size)
            {
                return BulkStatus.Malformed;
            }

            var value = BulkCodec.ReadValue(payload[(offset + BulkCodec.EntryOverhead)..], type);
            offset += BulkCodec.EntryOverhead + size;

            var definition = TunableCatalog.All.FirstOrDefault(d => (ushort)d.Key == key);
            if (definition is null)
            {
                rejected.Add((key, (byte)type, TunableRejectReason.UnknownKey));
                continue;
            }

            if (definition.Type != type)
            {
                rejected.Add((key, (byte)type, TunableRejectReason.WrongType));
                continue;
            }

            if (!seen.Add(definition.Key))
            {
                return BulkStatus.DuplicateKey;
            }

            next[definition.Key] = Math.Clamp(value, definition.Min, definition.Max);
        }

        foreach (var (key, value) in next)
        {
            _adopted[key] = value;
        }

        _rejected.AddRange(rejected);
        PushToOwners();
        return BulkStatus.Ok;
    }

    /// <summary><c>tunable_set_write_echo</c>: the whole adopted table, then what the last apply skipped.</summary>
    public byte[] WriteEcho()
    {
        var echo = new byte[BulkProtocolInfo.TunablesEchoMaxLength];
        var o = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(echo, (ushort)TunableCatalog.All.Count);
        o += 2;
        foreach (var d in TunableCatalog.All)
        {
            o += BulkCodec.WriteEntry(echo.AsSpan(o), (ushort)d.Key, d.Type, _adopted[d.Key]);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(echo.AsSpan(o), (ushort)_rejected.Count);
        o += 2;
        foreach (var (key, type, reason) in _rejected)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(echo.AsSpan(o), key);
            echo[o + 2] = type;
            echo[o + 3] = (byte)reason;
            o += BulkCodec.RejectionSize;
        }

        return echo[..o];
    }

    private void PushToOwners()
    {
        _link.Adopt(_adopted);
        _input.Publish(InputTunableValues.From(_adopted));
    }
}
