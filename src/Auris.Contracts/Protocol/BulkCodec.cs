using System.Buffers.Binary;

namespace Auris.Contracts.Protocol;

/// <summary>
/// Byte-level helpers for the Bulk channel's transfers (docs/root/05-interoperability.md §5.3): the header, the
/// <c>key · type · value</c> entries and the CRC. The layouts are the generated contract's (<see cref="BulkHeader"/>,
/// <see cref="TunableType"/>); this only reads and writes them, so Auris Service and Virtual Pod encode them one way.
/// What a malformed payload means is each side's own policy, not decided here.
/// </summary>
public static class BulkCodec
{
    /// <summary>A <c>TunablesSet</c> entry's fixed part: key u16 and type u8.</summary>
    public const int EntryOverhead = 3;

    /// <summary>One <c>TunablesEcho</c> rejection: key u16, type u8, reason u8.</summary>
    public const int RejectionSize = 4;

    public static void WriteHeader(Span<byte> destination, in BulkHeader header)
    {
        destination[0] = (byte)header.Kind;
        destination[1] = (byte)header.Status;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], header.Seq);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], header.Crc32);
    }

    /// <summary>False when <paramref name="source"/> is shorter than a header.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> source, out BulkHeader header)
    {
        header = default;
        if (source.Length < BulkProtocolInfo.HeaderSize)
        {
            return false;
        }

        header = new BulkHeader
        {
            Kind = (BulkKind)source[0],
            Status = (BulkStatus)source[1],
            Seq = BinaryPrimitives.ReadUInt16LittleEndian(source[2..]),
            Length = BinaryPrimitives.ReadUInt32LittleEndian(source[4..]),
            Crc32 = BinaryPrimitives.ReadUInt32LittleEndian(source[8..]),
        };
        return true;
    }

    /// <summary>A whole transfer: the header for <paramref name="payload"/>, its CRC computed, then the payload.</summary>
    public static byte[] Frame(BulkKind kind, BulkStatus status, ushort seq, ReadOnlySpan<byte> payload)
    {
        var transfer = new byte[BulkProtocolInfo.HeaderSize + payload.Length];
        WriteHeader(transfer, new BulkHeader
        {
            Kind = kind,
            Status = status,
            Seq = seq,
            Length = (uint)payload.Length,
            Crc32 = Crc32(payload),
        });
        payload.CopyTo(transfer.AsSpan(BulkProtocolInfo.HeaderSize));
        return transfer;
    }

    /// <summary>Writes one entry; returns its size. The value is truncated to the type's width (two's complement).</summary>
    public static int WriteEntry(Span<byte> destination, ushort key, TunableType type, long value)
    {
        var size = TunableCatalog.SizeOf(type);
        BinaryPrimitives.WriteUInt16LittleEndian(destination, key);
        destination[2] = (byte)type;
        var raw = (uint)value;
        for (var i = 0; i < size; i++)
        {
            destination[EntryOverhead + i] = (byte)(raw >> (8 * i));
        }

        return EntryOverhead + size;
    }

    /// <summary>A value of <paramref name="type"/>, sign-extended for the signed types.</summary>
    public static long ReadValue(ReadOnlySpan<byte> source, TunableType type)
    {
        var size = TunableCatalog.SizeOf(type);
        uint raw = 0;
        for (var i = 0; i < size; i++)
        {
            raw |= (uint)source[i] << (8 * i);
        }

        return type switch
        {
            TunableType.I8 => (sbyte)raw,
            TunableType.I16 => (short)raw,
            TunableType.I32 => (int)raw,
            _ => raw,
        };
    }

    /// <summary>A <c>TunablesSet</c> payload: one entry per override, in the catalog's types, in the order given.</summary>
    public static byte[] WriteTunablesSet(IEnumerable<KeyValuePair<TunableKey, long>> overrides)
    {
        var payload = new List<byte>();
        Span<byte> entry = stackalloc byte[EntryOverhead + 4];
        foreach (var (key, value) in overrides)
        {
            var definition = TunableCatalog.All.First(d => d.Key == key);
            payload.AddRange(entry[..WriteEntry(entry, (ushort)key, definition.Type, value)]);
        }

        return [.. payload];
    }

    /// <summary>
    /// A <c>TunablesEcho</c> payload: the Pod's whole table, and what it skipped. False when the payload is cut short or
    /// carries a type with no known size — a reply that cannot be what the Pod meant.
    /// </summary>
    public static bool TryReadTunablesEcho(ReadOnlySpan<byte> payload, out TunablesEcho echo)
    {
        echo = new TunablesEcho([], []);
        if (payload.Length < 2)
        {
            return false;
        }

        var values = new List<TunableEntry>();
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        var o = 2;
        for (var i = 0; i < count; i++)
        {
            if (payload.Length - o < EntryOverhead)
            {
                return false;
            }

            var key = BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]);
            var type = (TunableType)payload[o + 2];
            var size = TunableCatalog.SizeOf(type);
            if (size == 0 || payload.Length - o - EntryOverhead < size)
            {
                return false;
            }

            values.Add(new TunableEntry(key, type, ReadValue(payload[(o + EntryOverhead)..], type)));
            o += EntryOverhead + size;
        }

        if (payload.Length - o < 2)
        {
            return false;
        }

        var rejectedCount = BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]);
        o += 2;
        if (payload.Length - o < rejectedCount * RejectionSize)
        {
            return false;
        }

        var rejected = new List<TunableRejection>();
        for (var i = 0; i < rejectedCount; i++, o += RejectionSize)
        {
            rejected.Add(new TunableRejection(
                BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]), (TunableType)payload[o + 2], (TunableRejectReason)payload[o + 3]));
        }

        echo = new TunablesEcho(values, rejected);
        return true;
    }

    /// <summary>CRC-32 as zlib computes it: reflected, polynomial 0xEDB88320 — the firmware's <c>crc32</c>.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF_FFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB8_8320u & (0u - (crc & 1u)));
            }
        }

        return ~crc;
    }
}

/// <summary>One <c>key · type · value</c> entry as it travelled. The key is raw: a newer Pod's key may not be in this catalog.</summary>
public readonly record struct TunableEntry(ushort Key, TunableType Type, long Value);

/// <summary>An entry the Pod skipped, and why.</summary>
public readonly record struct TunableRejection(ushort Key, TunableType Type, TunableRejectReason Reason);

/// <summary>A decoded <c>TunablesEcho</c> payload: the Pod's whole adopted table, then the entries of the set it skipped.</summary>
public sealed record TunablesEcho(IReadOnlyList<TunableEntry> Values, IReadOnlyList<TunableRejection> Rejected);
