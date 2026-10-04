#!/usr/bin/env python3
"""Generates the Auris Pod <-> Auris Service control-channel protocol types.

Single source of truth: schema/control_protocol.yaml (docs/root/05-interoperability.md §5.4).
Emits:
  - src/Auris.Contracts/Protocol/ControlMessages.g.cs  (C#, Service + Nexus)
  - src/Auris.Pod/generated/auris_protocol.h            (C, firmware)

Run manually whenever the schema changes; generated output is committed
(docs/root/05-interoperability.md §5.4 — no build-time coupling between CMake and MSBuild).

Requires PyYAML (`pip install pyyaml`) — the one dev-only dependency this
tool introduces; nothing it emits pulls a serialization runtime onto the
firmware or into Contracts.
"""

from __future__ import annotations

import re
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import yaml

REPO_ROOT = Path(__file__).resolve().parents[2]
SCHEMA_PATH = Path(__file__).resolve().parent / "schema" / "control_protocol.yaml"
CSHARP_OUTPUT = REPO_ROOT / "src" / "Auris.Contracts" / "Protocol" / "ControlMessages.g.cs"
C_OUTPUT = REPO_ROOT / "src" / "Auris.Pod" / "generated" / "auris_protocol.h"

PRIMITIVE_SIZES = {"u8": 1, "u16": 2, "u32": 4}
PRIMITIVE_CSHARP = {"u8": "byte", "u16": "ushort", "u32": "uint"}
PRIMITIVE_C = {"u8": "uint8_t", "u16": "uint16_t", "u32": "uint32_t"}

BANNER_LINE = "GENERATED — DO NOT EDIT. Source: tools/protocol-gen/schema/control_protocol.yaml"
BANNER_LINE2 = "Regenerate with: python tools/protocol-gen/generate.py"


def pascal_to_snake(name: str) -> str:
    s = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", name)
    return s.lower()


@dataclass
class Field:
    name: str
    type: str


@dataclass
class StructType:
    name: str
    fields: list[Field]


@dataclass
class BytesType:
    name: str
    length: int


@dataclass
class EnumValue:
    name: str
    value: int


@dataclass
class EnumType:
    name: str
    underlying: str
    flags: bool
    doc: str | None
    values: list[EnumValue]


@dataclass
class Message:
    id: int
    name: str
    direction: str
    pinned: bool
    fields: list[Field]


@dataclass
class RetiredMessage:
    id: int
    name: str


@dataclass
class Schema:
    protocol_version: int
    max_frame_size: int
    header_size: int
    constants: dict[str, int]
    types: dict[str, StructType | BytesType]
    enums: dict[str, EnumType]
    messages: list[Message]
    retired: list[RetiredMessage]


def load_schema(path: Path) -> Schema:
    raw: dict[str, Any] = yaml.safe_load(path.read_text(encoding="utf-8"))

    constants: dict[str, int] = dict(raw.get("constants", {}))

    types: dict[str, StructType | BytesType] = {}
    for name, spec in (raw.get("types") or {}).items():
        if spec["kind"] == "struct":
            types[name] = StructType(name, [Field(f["name"], f["type"]) for f in spec["fields"]])
        elif spec["kind"] == "bytes":
            length_ref = spec["length"]
            length = constants[length_ref] if isinstance(length_ref, str) else int(length_ref)
            types[name] = BytesType(name, length)
        else:
            raise ValueError(f"Unknown type kind '{spec['kind']}' for type '{name}'")

    enums: dict[str, EnumType] = {}
    for name, spec in (raw.get("enums") or {}).items():
        values = [EnumValue(v["name"], int(v["value"])) for v in spec["values"]]
        enums[name] = EnumType(name, spec["underlying"], bool(spec.get("flags", False)), spec.get("doc"), values)

    messages: list[Message] = []
    for m in raw["messages"]:
        fields = [Field(f["name"], f["type"]) for f in m.get("fields", [])]
        messages.append(Message(int(m["id"]), m["name"], m["direction"], bool(m.get("pinned", False)), fields))

    retired = [RetiredMessage(int(r["id"]), r["name"]) for r in (raw.get("retired") or [])]

    return Schema(
        protocol_version=int(raw["protocol_version"]),
        max_frame_size=int(raw["max_frame_size"]),
        header_size=int(raw["header_size"]),
        constants=constants,
        types=types,
        enums=enums,
        messages=messages,
        retired=retired,
    )


GENERATED_ID_LINE = re.compile(r"^\s+(\w+) = 0x([0-9A-Fa-f]{2}),")


def previously_generated_ids(path: Path = CSHARP_OUTPUT) -> dict[int, str]:
    """The message IDs in the committed C# output, i.e. what the last run of this generator handed out.

    Read from the ControlMessageId enum, the only place the output lists `Name = 0xNN,`. Empty when there is no
    output yet (a first run has nothing to compare against). An output that exists but yields no IDs is an error, not
    an empty record: it means emit_csharp's format changed under this parser, and quietly reading nothing would turn
    the deleted-without-retiring check off.
    """
    if not path.exists():
        return {}
    ids: dict[int, str] = {}
    in_enum = False
    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith("public enum ControlMessageId"):
            in_enum = True
        elif in_enum and line.startswith("}"):
            break
        elif in_enum and (match := GENERATED_ID_LINE.match(line)):
            ids[int(match.group(2), 16)] = match.group(1)
    if not ids:
        raise SystemExit(
            f"Could not read any message ID from {path.name}, although it exists: the generated format no longer matches "
            f"previously_generated_ids(). Update the parser to the new format before regenerating.")
    return ids


def validate(schema: Schema, previous_ids: dict[int, str] | None = None) -> None:
    """Refuses a schema that breaks the catalog's rules.

    `previous_ids` is what the last generation handed out; by default it is read from the committed C# output.
    """
    if previous_ids is None:
        previous_ids = previously_generated_ids()
    errors: list[str] = []

    seen_ids: dict[int, str] = {}
    seen_names: set[str] = set()
    for m in schema.messages:
        if m.direction == "S2P" and not (0x01 <= m.id <= 0x7F):
            errors.append(f"{m.name}: S2P id 0x{m.id:02X} outside 0x01-0x7F")
        elif m.direction == "P2S" and not (0x81 <= m.id <= 0xFF):
            errors.append(f"{m.name}: P2S id 0x{m.id:02X} outside 0x81-0xFF")
        elif m.direction not in ("S2P", "P2S"):
            errors.append(f"{m.name}: unknown direction '{m.direction}'")

        if m.id in seen_ids:
            errors.append(f"{m.name}: duplicate id 0x{m.id:02X} (also used by {seen_ids[m.id]})")
        seen_ids[m.id] = m.name

        if m.name in seen_names:
            errors.append(f"duplicate message name '{m.name}'")
        seen_names.add(m.name)

    # Append-only allocation (docs/service/16-pod-protocol.md §16.1): a retired ID is never handed out again. A reused
    # name is refused too — code or a log that still says the old name would silently mean the new message.
    retired_ids: dict[int, str] = {}
    for r in schema.retired:
        if r.id in retired_ids:
            errors.append(f"retired id 0x{r.id:02X} listed twice ({retired_ids[r.id]}, {r.name})")
        retired_ids[r.id] = r.name
        if r.id in seen_ids:
            errors.append(f"{seen_ids[r.id]}: id 0x{r.id:02X} was retired from {r.name} and may not be reused")
        if r.name in seen_names:
            errors.append(f"{r.name}: the name of a retired message (0x{r.id:02X}) may not be reused")

    # The retired list only works if a removal goes through it. The committed C# output is the record of the IDs the
    # last generation handed out: one of them missing now, and not retired, means a message was simply deleted.
    for old_id, old_name in previous_ids.items():
        if old_id not in seen_ids and old_id not in retired_ids:
            errors.append(
                f"{old_name} (0x{old_id:02X}) is in the last generated output but no longer in the schema: "
                f"move it to 'retired' rather than deleting it")

    if errors:
        raise SystemExit("Schema validation failed:\n" + "\n".join(f"  - {e}" for e in errors))


def field_size(schema: Schema, type_name: str) -> int:
    if type_name in PRIMITIVE_SIZES:
        return PRIMITIVE_SIZES[type_name]
    if type_name in schema.enums:
        return PRIMITIVE_SIZES[schema.enums[type_name].underlying]
    t = schema.types.get(type_name)
    if isinstance(t, StructType):
        return sum(field_size(schema, f.type) for f in t.fields)
    if isinstance(t, BytesType):
        return t.length
    raise ValueError(f"Unknown field type '{type_name}'")


def payload_size(schema: Schema, message: Message) -> int:
    return sum(field_size(schema, f.type) for f in message.fields)


# --------------------------------------------------------------------------- C# emission


def csharp_field_type(schema: Schema, type_name: str) -> str:
    if type_name in PRIMITIVE_CSHARP:
        return PRIMITIVE_CSHARP[type_name]
    if type_name in schema.enums or type_name in schema.types:
        return type_name
    raise ValueError(f"Unknown field type '{type_name}'")


def emit_csharp(schema: Schema) -> str:
    lines: list[str] = []
    w = lines.append

    w("// " + "=" * 96)
    w(f"// {BANNER_LINE}")
    w(f"// {BANNER_LINE2}")
    w("//")
    w("// Shape: blittable, Pack = 1, little-endian, one struct per message, static abstract Id.")
    w("// " + "=" * 96)
    w("")
    w("using System.Runtime.CompilerServices;")
    w("using System.Runtime.InteropServices;")
    w("using System.Text;")
    w("")
    w("namespace Auris.Contracts.Protocol;")
    w("")
    w("public static class ProtocolInfo")
    w("{")
    w(f"    /// <summary>Control-channel protocol version carried by <see cref=\"Handshake\"/> (docs/root/05-interoperability.md §5.6).</summary>")
    w(f"    public const ushort Version = {schema.protocol_version};")
    w("")
    w("    /// <summary>")
    w("    /// Declared maximum control-channel frame size (docs/service/16-pod-protocol.md §16.1). Frames are never padded to it:")
    w("    /// a transfer is always exactly <see cref=\"HeaderSize\"/> + sizeof(payload) bytes.")
    w("    /// </summary>")
    w(f"    public const int MaxFrameSize = {schema.max_frame_size};")
    w("")
    w("    /// <summary>Frame header: 1 byte message ID.</summary>")
    w(f"    public const int HeaderSize = {schema.header_size};")
    w("")
    w("    /// <summary>Volume on the wire is basis points of the Core Audio scalar (0..10000 ⇔ 0.0..1.0).</summary>")
    w(f"    public const ushort VolumeFullScale = {schema.constants['volume_full_scale']};")
    w("")
    w("    /// <summary><see cref=\"AudioName.Alias\"/> capacity in bytes (docs/service/16-pod-protocol.md §16.4).</summary>")
    w(f"    public const int AudioAliasLength = {schema.constants['audio_alias_length']};")
    w("}")
    w("")

    w("/// <summary>Service→Pod IDs use 0x01–0x7F, Pod→Service IDs use 0x81–0xFF; allocation is append-only (docs/service/16-pod-protocol.md §16.1).</summary>")
    w("public enum ControlMessageId : byte")
    w("{")
    w("    // Service -> Pod")
    for m in [m for m in schema.messages if m.direction == "S2P"]:
        pin = " // pinned (docs/service/16-pod-protocol.md §16.2)" if m.pinned else ""
        w(f"    {m.name} = 0x{m.id:02X},{pin}")
    w("")
    w("    // Pod -> Service")
    for m in [m for m in schema.messages if m.direction == "P2S"]:
        pin = " // pinned (docs/service/16-pod-protocol.md §16.2)" if m.pinned else ""
        w(f"    {m.name} = 0x{m.id:02X},{pin}")
    w("}")
    w("")

    for ename, e in schema.enums.items():
        if e.doc:
            w(f"/// <summary>{e.doc}</summary>")
        if e.flags:
            w("[Flags]")
        underlying = PRIMITIVE_CSHARP[e.underlying]
        w(f"public enum {ename} : {underlying}")
        w("{")
        if e.flags:
            w("    None = 0,")
        for v in e.values:
            w(f"    {v.name} = {v.value},")
        w("}")
        w("")

    for tname, t in schema.types.items():
        if isinstance(t, StructType):
            w("[StructLayout(LayoutKind.Sequential, Pack = 1)]")
            w(f"public struct {tname}")
            w("{")
            for f in t.fields:
                w(f"    public {csharp_field_type(schema, f.type)} {f.name};")
            w("")
            ctor_params = ", ".join(f"{csharp_field_type(schema, f.type)} {f.name.lower()}" for f in t.fields)
            w(f"    public {tname}({ctor_params})")
            w("    {")
            for f in t.fields:
                w(f"        {f.name} = {f.name.lower()};")
            w("    }")
            w("")
            fmt = ".".join(f"{{{f.name}}}" for f in t.fields)
            w(f"    public override readonly string ToString() => $\"{fmt}\";")
            w("}")
            w("")
        elif isinstance(t, BytesType):
            w(f"[InlineArray({t.length})]")
            w(f"public struct {tname}")
            w("{")
            w("    private byte _element0;")
            w("")
            w("    /// <summary>UTF-8, null-padded; truncated on a character boundary so no partial code point is ever sent.</summary>")
            w(f"    public static {tname} FromString(string value)")
            w("    {")
            w(f"        var result = default({tname});")
            w("        Span<byte> span = result;")
            w("        var encoder = Encoding.UTF8.GetEncoder();")
            w("        encoder.Convert(value, span, flush: true, out _, out _, out _);")
            w("        return result;")
            w("    }")
            w("")
            w(f"    public static string ToString(in {tname} value)")
            w("    {")
            w("        ReadOnlySpan<byte> span = value;")
            w("        var length = span.IndexOf((byte)0);")
            w("        return Encoding.UTF8.GetString(length < 0 ? span : span[..length]);")
            w("    }")
            w("}")
            w("")

    w("// ---------------------------------------------------------------- Service -> Pod")
    w("")
    for m in [m for m in schema.messages if m.direction == "S2P"]:
        emit_csharp_message(w, schema, m)

    w("// ---------------------------------------------------------------- Pod -> Service")
    w("")
    for m in [m for m in schema.messages if m.direction == "P2S"]:
        emit_csharp_message(w, schema, m)

    return "\n".join(lines).rstrip() + "\n"


def emit_csharp_message(w, schema: Schema, m: Message) -> None:
    w("[StructLayout(LayoutKind.Sequential, Pack = 1)]")
    w(f"public struct {m.name} : IControlMessage")
    w("{")
    w(f"    public static ControlMessageId Id => ControlMessageId.{m.name};")
    w(f"    public static int PayloadSize => {payload_size(schema, m)};")
    for f in m.fields:
        w(f"    public {csharp_field_type(schema, f.type)} {f.name};")
    w("}")
    w("")


# --------------------------------------------------------------------------- C emission


def c_struct_field(schema: Schema, f: Field) -> str:
    if f.type in PRIMITIVE_C:
        return f"    {PRIMITIVE_C[f.type]} {pascal_to_snake(f.name)};"
    if f.type in schema.enums:
        # Stored as the raw underlying integer, not the enum type: struct packing/ABI is a
        # contract property here (docs/root/05-interoperability.md §5.4), not left to compiler enum-sizing
        # behavior. Named constants for this field are the AURIS_<ENUM>_* #defines below.
        underlying = PRIMITIVE_C[schema.enums[f.type].underlying]
        return f"    {underlying} {pascal_to_snake(f.name)}; // see AURIS_{pascal_to_snake(f.type).upper()}_*"
    t = schema.types.get(f.type)
    if isinstance(t, StructType):
        return f"    auris_{pascal_to_snake(f.type)}_t {pascal_to_snake(f.name)};"
    if isinstance(t, BytesType):
        return f"    uint8_t {pascal_to_snake(f.name)}[{t.length}];"
    raise ValueError(f"Unknown field type '{f.type}'")


def emit_c(schema: Schema) -> str:
    lines: list[str] = []
    w = lines.append

    guard = "AURIS_PROTOCOL_H"
    w("// " + "=" * 96)
    w(f"// {BANNER_LINE}")
    w(f"// {BANNER_LINE2}")
    w("// " + "=" * 96)
    w(f"#ifndef {guard}")
    w(f"#define {guard}")
    w("")
    w("#include <stdint.h>")
    w("#include <stddef.h>")
    w("")
    w("#ifdef __cplusplus")
    w('extern "C" {')
    w("#endif")
    w("")
    w(f"#define AURIS_PROTOCOL_VERSION {schema.protocol_version}u")
    w(f"#define AURIS_FRAME_HEADER_SIZE {schema.header_size}u")
    w(f"#define AURIS_FRAME_MAX_SIZE {schema.max_frame_size}u")
    for cname, cvalue in schema.constants.items():
        w(f"#define AURIS_{cname.upper()} {cvalue}u")
    w("")

    w("typedef enum {")
    w("    // Service -> Pod")
    for m in [m for m in schema.messages if m.direction == "S2P"]:
        pin = " /* pinned, docs/service/16-pod-protocol.md §16.2 */" if m.pinned else ""
        w(f"    AURIS_MSG_{pascal_to_snake(m.name).upper()} = 0x{m.id:02X},{pin}")
    w("")
    w("    // Pod -> Service")
    for m in [m for m in schema.messages if m.direction == "P2S"]:
        pin = " /* pinned, docs/service/16-pod-protocol.md §16.2 */" if m.pinned else ""
        w(f"    AURIS_MSG_{pascal_to_snake(m.name).upper()} = 0x{m.id:02X},{pin}")
    w("} auris_control_message_id_t;")
    w("")

    for ename, e in schema.enums.items():
        prefix = f"AURIS_{pascal_to_snake(ename).upper()}"
        if e.doc:
            w(f"// {e.doc}")
        for v in e.values:
            w(f"#define {prefix}_{pascal_to_snake(v.name).upper()} 0x{v.value:02X}u")
        w("")

    w("#pragma pack(push, 1)")
    w("")
    for tname, t in schema.types.items():
        if isinstance(t, StructType):
            w(f"typedef struct {{")
            for f in t.fields:
                w(c_struct_field(schema, f))
            w(f"}} auris_{pascal_to_snake(tname)}_t;")
            w("")

    for m in schema.messages:
        w(f"typedef struct {{")
        if not m.fields:
            w("    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()")
        for f in m.fields:
            w(c_struct_field(schema, f))
        w(f"}} auris_{pascal_to_snake(m.name)}_t;")
        w("")

    w("#pragma pack(pop)")
    w("")

    for m in schema.messages:
        size = payload_size(schema, m)
        if m.fields:
            w(f"_Static_assert(sizeof(auris_{pascal_to_snake(m.name)}_t) == {size}, \"auris_{pascal_to_snake(m.name)}_t size mismatch\");")
    w("")
    w("// Empty-payload messages carry a placeholder byte in C (unlike the C# side, where an")
    w("// interface-typed struct can be truly zero-sized); AURIS_MSG_*_PAYLOAD_SIZE is always")
    w("// the real wire payload size (0 for these), not sizeof() the placeholder struct.")
    for m in schema.messages:
        w(f"#define AURIS_MSG_{pascal_to_snake(m.name).upper()}_PAYLOAD_SIZE {payload_size(schema, m)}u")
    w("")

    w("#ifdef __cplusplus")
    w("}")
    w("#endif")
    w("")
    w(f"#endif // {guard}")

    return "\n".join(lines).rstrip() + "\n"


def main() -> None:
    schema = load_schema(SCHEMA_PATH)
    validate(schema)

    CSHARP_OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    CSHARP_OUTPUT.write_text(emit_csharp(schema), encoding="utf-8", newline="\n")
    print(f"wrote {CSHARP_OUTPUT.relative_to(REPO_ROOT)}")

    C_OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    C_OUTPUT.write_text(emit_c(schema), encoding="utf-8", newline="\n")
    print(f"wrote {C_OUTPUT.relative_to(REPO_ROOT)}")


if __name__ == "__main__":
    main()
