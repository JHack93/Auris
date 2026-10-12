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
