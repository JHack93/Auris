using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Protocol;

public enum FieldKind
{
    UInt16,
    Byte,
    Enum,
    FirmwareVersion,
    Text,
}

/// <summary>One payload field: its place in the frame and how to read and write it.</summary>
public sealed record MessageField(string Name, int Offset, int Size, FieldKind Kind, Type ClrType);

/// <summary>One catalog message, as the generated Contracts struct declares it.</summary>
public sealed record MessageInfo(ControlMessageId Id, string Name, int PayloadSize, IReadOnlyList<MessageField> Fields)
{
    /// <summary>Service→Pod IDs are below 0x80 (docs/service/16-pod-protocol.md §16.1).</summary>
    public bool ToPod => (byte)Id < 0x80;

    public int FrameSize => ProtocolInfo.HeaderSize + PayloadSize;
}

/// <summary>A frame read back field by field. A frame too short for its message still yields the fields it holds —
/// how a legacy Handshake without <c>BuildType</c> reads (docs/service/16-pod-protocol.md §16.2).</summary>
public sealed record DecodedFrame(ControlMessageId? Id, string Name, bool WellFormed, JsonObject Fields, string Text);

/// <summary>
/// Every control-channel message, read by reflection from the generated structs in <c>Auris.Contracts</c>, so the
/// catalog follows the schema without being regenerated (docs/root/05-interoperability.md §5.4). Encodes any message
/// from field text — the bench's typed send — and decodes any frame, malformed ones included.
/// </summary>
public static class MessageCatalog
{
    private static readonly Dictionary<ControlMessageId, MessageInfo> ById;
    private static readonly Dictionary<string, MessageInfo> ByName;

    static MessageCatalog()
    {
        var messages = typeof(IControlMessage).Assembly.GetTypes()
            .Where(t => t.IsValueType && typeof(IControlMessage).IsAssignableFrom(t))
            .Select(Describe)
            .ToList();
        ById = messages.ToDictionary(m => m.Id);
        ByName = messages.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyCollection<MessageInfo> All => ById.Values;

    public static bool TryGet(ControlMessageId id, out MessageInfo info) => ById.TryGetValue(id, out info!);

    public static MessageInfo Get(string name) =>
        ByName.TryGetValue(name, out var info)
            ? info
            : throw new BenchException($"no message '{name}'; the catalog has {string.Join(", ", ById.Values.OrderBy(m => (byte)m.Id).Select(m => m.Name))}");

    /// <summary>
    /// Encodes <paramref name="name"/> from <paramref name="fields"/> (field name → text). A field left out is zero.
    /// Numbers are decimal or <c>0x</c> hex; a byte also takes on/off/true/false; an enum takes its names (flags
    /// joined with <c>,</c> or <c>|</c>) or a number; a firmware version is <c>a.b.c</c>; text is UTF-8, cut to fit.
    /// </summary>
    public static byte[] Encode(string name, IReadOnlyDictionary<string, string> fields)
    {
        var info = Get(name);
        var frame = new byte[info.FrameSize];
        frame[0] = (byte)info.Id;
        foreach (var (key, text) in fields)
        {
            var field = info.Fields.FirstOrDefault(f => f.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? throw new BenchException(info.Fields.Count == 0
                    ? $"{info.Name} has no fields"
                    : $"{info.Name} has no field '{key}'; its fields are {string.Join(", ", info.Fields.Select(f => f.Name))}");
            Write(field, text, frame.AsSpan(ProtocolInfo.HeaderSize + field.Offset, field.Size));
        }

        return frame;
    }

    public static DecodedFrame Decode(ReadOnlySpan<byte> frame)
    {
        var text = ControlFrameFormatter.Describe(frame);
        if (frame.IsEmpty || !ById.TryGetValue((ControlMessageId)frame[0], out var info))
        {
            var unknown = new JsonObject { ["bytes"] = Convert.ToHexString(frame) };
            return new DecodedFrame(null, frame.IsEmpty ? "Empty" : $"Unknown0x{frame[0]:X2}", false, unknown, text);
        }

        var fields = new JsonObject();
        var payload = frame[ProtocolInfo.HeaderSize..];
        foreach (var field in info.Fields)
        {
            if (field.Offset + field.Size <= payload.Length)
            {
                fields[field.Name] = Read(field, payload.Slice(field.Offset, field.Size));
            }
        }

        if (payload.Length > info.PayloadSize)
        {
            fields["extra"] = Convert.ToHexString(payload[info.PayloadSize..]);
        }

        return new DecodedFrame(info.Id, info.Name, payload.Length == info.PayloadSize, fields, text);
    }

    private static MessageInfo Describe(Type type)
    {
        var id = (ControlMessageId)type.GetProperty(nameof(IControlMessage.Id), BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var payloadSize = (int)type.GetProperty(nameof(IControlMessage.PayloadSize), BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        // Pack = 1, sequential: each field starts where the previous one ends.
        var fields = new List<MessageField>();
        var offset = 0;
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            var size = SizeOf(field.FieldType);
            fields.Add(new MessageField(field.Name, offset, size, KindOf(field.FieldType), field.FieldType));
            offset += size;
        }

        if (offset != payloadSize)
        {
            throw new InvalidOperationException($"{type.Name}: fields add up to {offset} bytes, the message declares {payloadSize}. The catalog no longer matches the generated code.");
        }

        return new MessageInfo(id, type.Name, payloadSize, fields);
    }

    private static int SizeOf(Type type)
    {
        if (type.IsEnum)
        {
            return SizeOf(Enum.GetUnderlyingType(type));
        }

        if (type.IsPrimitive)
        {
            return System.Runtime.InteropServices.Marshal.SizeOf(type);
        }

        var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return type.GetCustomAttribute<InlineArrayAttribute>() is { } inline
            ? inline.Length * SizeOf(fields[0].FieldType)
            : fields.Sum(f => SizeOf(f.FieldType));
    }

    private static FieldKind KindOf(Type type) =>
        type == typeof(ushort) ? FieldKind.UInt16
        : type == typeof(byte) ? FieldKind.Byte
        : type.IsEnum ? FieldKind.Enum
        : type == typeof(FirmwareVersion) ? FieldKind.FirmwareVersion
        : type.GetCustomAttribute<InlineArrayAttribute>() is not null ? FieldKind.Text
        : throw new InvalidOperationException($"field type {type.Name} is not one the bench knows how to read");

    private static void Write(MessageField field, string text, Span<byte> destination)
    {
        switch (field.Kind)
        {
            case FieldKind.UInt16:
                BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)ParseNumber(field, text, ushort.MaxValue));
                break;

            case FieldKind.Byte:
                destination[0] = text.ToLowerInvariant() switch
                {
                    "on" or "true" or "yes" => 1,
                    "off" or "false" or "no" => 0,
                    _ => (byte)ParseNumber(field, text, byte.MaxValue),
                };
                break;

            case FieldKind.Enum:
                destination[0] = ParseEnum(field, text);
                break;

            case FieldKind.FirmwareVersion:
                var parts = text.Split('.');
                if (parts.Length != 3 || !parts.All(p => byte.TryParse(p, CultureInfo.InvariantCulture, out _)))
                {
                    throw new BenchException($"{field.Name} must be a.b.c, each 0-255; got '{text}'");
                }

                for (var i = 0; i < 3; i++)
                {
                    destination[i] = byte.Parse(parts[i], CultureInfo.InvariantCulture);
                }

                break;

            case FieldKind.Text:
                // As the generated FromString does: UTF-8, cut on a character boundary, null-padded.
                Encoding.UTF8.GetEncoder().Convert(text, destination, flush: true, out _, out _, out _);
                break;
        }
    }

    private static JsonNode Read(MessageField field, ReadOnlySpan<byte> source) => field.Kind switch
    {
        // Numbers as int, so every reader takes them with GetValue<int>() whatever their wire width.
        FieldKind.UInt16 => (int)BinaryPrimitives.ReadUInt16LittleEndian(source),
        FieldKind.Byte => (int)source[0],
        FieldKind.Enum => EnumText(field.ClrType, source[0]),
        FieldKind.FirmwareVersion => $"{source[0]}.{source[1]}.{source[2]}",
        FieldKind.Text => Encoding.UTF8.GetString(source.IndexOf((byte)0) is var end and >= 0 ? source[..end] : source),
        _ => throw new InvalidOperationException(),
    };

    private static string EnumText(Type type, byte value)
    {
        var boxed = Enum.ToObject(type, value);
        var text = boxed.ToString()!;

        // An undefined value prints as a bare number, which is what it is.
        return text.Replace(", ", "|");
    }

    private static uint ParseNumber(MessageField field, string text, uint max)
    {
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > max)
        {
            throw new BenchException($"{field.Name} must be a number 0-{max}; got '{text}'");
        }

        return value;
    }

    private static byte ParseEnum(MessageField field, string text)
    {
        if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= byte.MaxValue)
        {
            return (byte)number;
        }

        if (Enum.TryParse(field.ClrType, text.Replace('|', ','), ignoreCase: true, out var parsed))
        {
            return Convert.ToByte(parsed, CultureInfo.InvariantCulture);
        }

        throw new BenchException($"{field.Name} takes {string.Join(", ", Enum.GetNames(field.ClrType))} (flags joined with '|') or a number; got '{text}'");
    }
}
