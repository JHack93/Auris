#!/usr/bin/env python3
"""Generates the Auris Pod <-> Auris Service protocol types: the control channel's messages, the Bulk
channel's transfer header and kinds, and the Pod tunables catalog.

Single source of truth: schema/control_protocol.yaml (docs/root/05-interoperability.md §5.4).
Emits:
  - src/Auris.Contracts/Protocol/ControlMessages.g.cs  (C#, Service + Nexus: control channel)
  - src/Auris.Contracts/Protocol/BulkProtocol.g.cs     (C#, Service + Nexus: Bulk channel, tunables)
  - src/Auris.Pod/generated/auris_protocol.h            (C, firmware: all of it)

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
CSHARP_BULK_OUTPUT = REPO_ROOT / "src" / "Auris.Contracts" / "Protocol" / "BulkProtocol.g.cs"
C_OUTPUT = REPO_ROOT / "src" / "Auris.Pod" / "generated" / "auris_protocol.h"

PRIMITIVE_SIZES = {"u8": 1, "u16": 2, "u32": 4}
PRIMITIVE_CSHARP = {"u8": "byte", "u16": "ushort", "u32": "uint"}
PRIMITIVE_C = {"u8": "uint8_t", "u16": "uint16_t", "u32": "uint32_t"}

# A tunable's wire type: its size and the range it can hold. Names match the TunableType enum's values, lower-cased.
TUNABLE_TYPES: dict[str, tuple[int, int, int]] = {
    "u8": (1, 0, 0xFF),
    "i8": (1, -0x80, 0x7F),
    "u16": (2, 0, 0xFFFF),
    "i16": (2, -0x8000, 0x7FFF),
    "u32": (4, 0, 0xFFFF_FFFF),
    "i32": (4, -0x8000_0000, 0x7FFF_FFFF),
}
TUNABLE_GROUPS = ("link", "input")

# A TunablesSet entry is key u16 + type u8 + value; a TunablesEcho rejection is key u16 + type u8 + reason u8.
TUNABLE_ENTRY_OVERHEAD = 3
TUNABLE_REJECTION_SIZE = 4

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
class BulkKind:
    id: int
    name: str
    direction: str


@dataclass
class Tunable:
    key: int
    name: str  # snake_case, as the firmware's field
    group: str
    type: str
    default: int
    min: int
    max: int
    doc: str

    @property
    def pascal(self) -> str:
        return "".join(part.capitalize() for part in self.name.split("_"))

    @property
    def kebab(self) -> str:
        return self.name.replace("_", "-")


@dataclass
class RetiredTunable:
    key: int
    name: str


@dataclass
class Bulk:
    packet_size: int
    header: list[Field]
    kinds: list[BulkKind]
    retired_kinds: list[RetiredMessage]
    enums: dict[str, EnumType]  # BulkKind first, synthesised from `kinds`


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
    bulk: Bulk
    tunables: list[Tunable]
    retired_tunables: list[RetiredTunable]


def load_enums(raw_enums: dict[str, Any] | None) -> dict[str, EnumType]:
    enums: dict[str, EnumType] = {}
    for name, spec in (raw_enums or {}).items():
        values = [EnumValue(v["name"], int(v["value"])) for v in spec["values"]]
        enums[name] = EnumType(name, spec["underlying"], bool(spec.get("flags", False)), spec.get("doc"), values)
    return enums


def load_bulk(raw: dict[str, Any]) -> Bulk:
    kinds = [BulkKind(int(k["id"]), k["name"], k["direction"]) for k in raw["kinds"]]
    kind_enum = EnumType(
        "BulkKind", "u8", False,
        "What a Bulk transfer carries. Service→Pod 0x01–0x7F, Pod→Service 0x81–0xFF; a reply is its request | 0x80.",
        [EnumValue(k.name, k.id) for k in kinds])
    return Bulk(
        packet_size=int(raw["packet_size"]),
        header=[Field(f["name"], f["type"]) for f in raw["header"]],
        kinds=kinds,
        retired_kinds=[RetiredMessage(int(r["id"]), r["name"]) for r in (raw.get("retired_kinds") or [])],
        enums={"BulkKind": kind_enum, **load_enums(raw.get("enums"))},
    )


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

    enums = load_enums(raw.get("enums"))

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
        bulk=load_bulk(raw["bulk"]),
        tunables=[
            Tunable(int(t["key"]), t["name"], t["group"], t["type"], int(t["default"]), int(t["min"]), int(t["max"]),
                    t["doc"])
            for t in raw["tunables"]
        ],
        retired_tunables=[RetiredTunable(int(r["key"]), r["name"]) for r in (raw.get("retired_tunables") or [])],
    )


GENERATED_ID_LINE = re.compile(r"^\s+(\w+) = 0x([0-9A-Fa-f]+),")


def read_generated_enum(path: Path, enum_name: str, required: bool) -> dict[int, str]:
    """The `Name = 0xNN,` members of one enum in a committed C# output, i.e. what the last run handed out.

    Empty when there is no output yet (a first run has nothing to compare against). For a `required` enum, an output
    that exists but yields no members is an error, not an empty record: it means the emitter's format changed under
    this parser, and quietly reading nothing would turn the deleted-without-retiring check off. A non-required enum
    (one newer than the output file) reads as empty when its declaration is absent; test_generate.py's round-trip test
    is what catches a format change for it.
    """
    if not path.exists():
        return {}
    ids: dict[int, str] = {}
    found = False
    in_enum = False
    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith(f"public enum {enum_name} "):
            in_enum = found = True
        elif in_enum and line.startswith("}"):
            break
        elif in_enum and (match := GENERATED_ID_LINE.match(line)):
            ids[int(match.group(2), 16)] = match.group(1)
    if not ids and (required or found):
        raise SystemExit(
            f"Could not read any {enum_name} value from {path.name}, although it exists: the generated format no longer "
            f"matches read_generated_enum(). Update the parser to the new format before regenerating.")
    return ids


def previously_generated_ids(path: Path = CSHARP_OUTPUT) -> dict[int, str]:
    """The control-message IDs the last generation handed out (the ControlMessageId enum)."""
    return read_generated_enum(path, "ControlMessageId", required=True)


@dataclass
class PreviousOutput:
    """What the last generation handed out, per append-only catalog."""
    message_ids: dict[int, str]
    bulk_kinds: dict[int, str]
    tunable_keys: dict[int, str]


def previous_output() -> PreviousOutput:
    return PreviousOutput(
        message_ids=previously_generated_ids(),
        bulk_kinds=read_generated_enum(CSHARP_BULK_OUTPUT, "BulkKind", required=False),
        tunable_keys=read_generated_enum(CSHARP_BULK_OUTPUT, "TunableKey", required=False),
    )


def check_append_only(
        errors: list[str], what: str, live: dict[int, str], live_names: set[str], retired: list[tuple[int, str]],
        previous: dict[int, str], width: int, retired_list: str) -> None:
    """The append-only rule shared by every catalog: a retired ID or name is never reused, and an ID the last output
    handed out never disappears without being retired. `live_names` is separate from `live` because a duplicate ID
    leaves only one of its names in the dict."""
    retired_ids: dict[int, str] = {}
    for rid, rname in retired:
        if rid in retired_ids:
            errors.append(f"retired {what} 0x{rid:0{width}X} listed twice ({retired_ids[rid]}, {rname})")
        retired_ids[rid] = rname
        if rid in live:
            errors.append(f"{live[rid]}: {what} 0x{rid:0{width}X} was retired from {rname} and may not be reused")
        if rname in live_names:
            errors.append(f"{rname}: the name of a retired {what} (0x{rid:0{width}X}) may not be reused")
    for old_id, old_name in previous.items():
        if old_id not in live and old_id not in retired_ids:
            errors.append(
                f"{old_name} (0x{old_id:0{width}X}) is in the last generated output but no longer in the schema: "
                f"move it to '{retired_list}' rather than deleting it")


def validate(schema: Schema, previous: PreviousOutput | dict[int, str] | None = None) -> None:
    """Refuses a schema that breaks the catalog's rules.

    `previous` is what the last generation handed out; by default it is read from the committed C# output. A bare
    dict is the control-message IDs alone (the other catalogs then count as a first run).
    """
    if previous is None:
        previous = previous_output()
    elif isinstance(previous, dict):
        previous = PreviousOutput(previous, {}, {})
    previous_ids = previous.message_ids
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
    # name is refused too — code or a log that still says the old name would silently mean the new message. The
    # retired list only works if a removal goes through it, so the committed C# output is the record of the IDs the last
    # generation handed out: one of them missing now, and not retired, means a message was simply deleted.
    check_append_only(
        errors, "message", seen_ids, seen_names, [(r.id, r.name) for r in schema.retired], previous_ids, 2, "retired")

    validate_bulk(schema, previous.bulk_kinds, errors)
    validate_tunables(schema, previous.tunable_keys, errors)

    if errors:
        raise SystemExit("Schema validation failed:\n" + "\n".join(f"  - {e}" for e in errors))


def validate_bulk(schema: Schema, previous_kinds: dict[int, str], errors: list[str]) -> None:
    bulk = schema.bulk
    live: dict[int, str] = {}
    for k in bulk.kinds:
        if k.direction == "S2P" and not (0x01 <= k.id <= 0x7F):
            errors.append(f"{k.name}: S2P kind 0x{k.id:02X} outside 0x01-0x7F")
        elif k.direction == "P2S" and not (0x81 <= k.id <= 0xFF):
            errors.append(f"{k.name}: P2S kind 0x{k.id:02X} outside 0x81-0xFF")
        elif k.direction not in ("S2P", "P2S"):
            errors.append(f"{k.name}: unknown direction '{k.direction}'")
        if k.id in live:
            errors.append(f"{k.name}: duplicate kind 0x{k.id:02X} (also used by {live[k.id]})")
        if k.name in live.values():
            errors.append(f"duplicate kind name '{k.name}'")
        live[k.id] = k.name
    check_append_only(
        errors, "kind", live, {k.name for k in bulk.kinds}, [(r.id, r.name) for r in bulk.retired_kinds],
        previous_kinds, 2, "retired_kinds")

    for f in bulk.header:
        if f.type not in PRIMITIVE_SIZES and f.type not in bulk.enums:
            errors.append(f"bulk header field {f.name}: unknown type '{f.type}'")
    if not errors and bulk_header_size(schema) > bulk.packet_size:
        errors.append("the bulk header does not fit in one packet")


def validate_tunables(schema: Schema, previous_keys: dict[int, str], errors: list[str]) -> None:
    live: dict[int, str] = {}
    for t in schema.tunables:
        if not (0x0001 <= t.key <= 0xFFFF):
            errors.append(f"{t.name}: key 0x{t.key:04X} outside 0x0001-0xFFFF")
        if t.key in live:
            errors.append(f"{t.name}: duplicate key 0x{t.key:04X} (also used by {live[t.key]})")
        if t.name in live.values():
            errors.append(f"duplicate tunable name '{t.name}'")
        live[t.key] = t.name
        if not re.fullmatch(r"[a-z][a-z0-9]*(_[a-z0-9]+)*", t.name):
            errors.append(f"{t.name}: tunable names are snake_case")
        if t.group not in TUNABLE_GROUPS:
            errors.append(f"{t.name}: unknown group '{t.group}' (one of {', '.join(TUNABLE_GROUPS)})")
        if t.type not in TUNABLE_TYPES:
            errors.append(f"{t.name}: unknown type '{t.type}'")
            continue
        _, lo, hi = TUNABLE_TYPES[t.type]
        if not (lo <= t.min <= t.max <= hi):
            errors.append(f"{t.name}: range {t.min}..{t.max} is empty or does not fit {t.type}")
        elif not (t.min <= t.default <= t.max):
            errors.append(f"{t.name}: default {t.default} outside {t.min}..{t.max}")
    # Pascal names become the C# enum's members: two snake names may not collapse to one.
    pascal = [t.pascal for t in schema.tunables]
    for name in {p for p in pascal if pascal.count(p) > 1}:
        errors.append(f"tunable names collide as '{name}'")
    check_append_only(
        errors, "tunable key", live, {t.name for t in schema.tunables},
        [(r.key, r.name) for r in schema.retired_tunables], previous_keys, 4, "retired_tunables")


def bulk_header_size(schema: Schema) -> int:
    return sum(
        PRIMITIVE_SIZES[f.type] if f.type in PRIMITIVE_SIZES else PRIMITIVE_SIZES[schema.bulk.enums[f.type].underlying]
        for f in schema.bulk.header)


def tunables_set_max_length(schema: Schema) -> int:
    """The longest valid TunablesSet: every tunable overridden once."""
    return sum(TUNABLE_ENTRY_OVERHEAD + TUNABLE_TYPES[t.type][0] for t in schema.tunables)


def tunables_echo_max_length(schema: Schema) -> int:
    """The longest TunablesEcho: the whole table, plus a rejection for every entry a maximal set can hold (the
    shortest entry being a 1-byte value)."""
    max_rejections = tunables_set_max_length(schema) // (TUNABLE_ENTRY_OVERHEAD + 1)
    return 2 + tunables_set_max_length(schema) + 2 + max_rejections * TUNABLE_REJECTION_SIZE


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


def emit_csharp_enum(w, e: EnumType) -> None:
    if e.doc:
        w(f"/// <summary>{e.doc}</summary>")
    if e.flags:
        w("[Flags]")
    w(f"public enum {e.name} : {PRIMITIVE_CSHARP[e.underlying]}")
    w("{")
    if e.flags:
        w("    None = 0,")
    for v in e.values:
        w(f"    {v.name} = 0x{v.value:02X},")
    w("}")
    w("")


def csharp_string(text: str) -> str:
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"') + '"'


def emit_csharp_bulk(schema: Schema) -> str:
    bulk = schema.bulk
    lines: list[str] = []
    w = lines.append

    w("// " + "=" * 96)
    w(f"// {BANNER_LINE}")
    w(f"// {BANNER_LINE2}")
    w("//")
    w("// The Bulk (Data) channel's transfer header and kinds, and the Pod tunables catalog")
    w("// (docs/root/05-interoperability.md §5.3, docs/pod/09-runtime-tunables.md §9).")
    w("// " + "=" * 96)
    w("")
    w("using System.Runtime.InteropServices;")
    w("")
    w("namespace Auris.Contracts.Protocol;")
    w("")
    w("public static class BulkProtocolInfo")
    w("{")
    w("    /// <summary>The Bulk endpoints' packet size; a transfer's header shares the first packet with the payload.</summary>")
    w(f"    public const int PacketSize = {bulk.packet_size};")
    w("")
    w("    /// <summary>Size of <see cref=\"BulkHeader\"/> on the wire.</summary>")
    w(f"    public const int HeaderSize = {bulk_header_size(schema)};")
    w("")
    w("    /// <summary>The longest valid <see cref=\"BulkKind.TunablesSet\"/> payload: every tunable overridden once.</summary>")
    w(f"    public const int TunablesSetMaxLength = {tunables_set_max_length(schema)};")
    w("")
    w("    /// <summary>The longest <see cref=\"BulkKind.TunablesEcho\"/> payload.</summary>")
    w(f"    public const int TunablesEchoMaxLength = {tunables_echo_max_length(schema)};")
    w("}")
    w("")

    for e in bulk.enums.values():
        emit_csharp_enum(w, e)

    w("/// <summary>The header that opens every Bulk transfer, in either direction. Little-endian, no padding.</summary>")
    w("[StructLayout(LayoutKind.Sequential, Pack = 1)]")
    w("public struct BulkHeader")
    w("{")
    for f in bulk.header:
        w(f"    public {csharp_field_type(schema, f.type) if f.type in PRIMITIVE_CSHARP else f.type} {f.name};")
    w("}")
    w("")

    w("/// <summary>Every Pod tunable's wire key: stable, append-only, never reused.</summary>")
    w("public enum TunableKey : ushort")
    w("{")
    for t in schema.tunables:
        w(f"    {t.pascal} = 0x{t.key:04X},")
    w("}")
    w("")
    w("/// <summary>Which firmware file owns a tunable: protocol timing paired with the PC, or input calibration.</summary>")
    w("public enum TunableGroup")
    w("{")
    for g in TUNABLE_GROUPS:
        w(f"    {g.capitalize()},")
    w("}")
    w("")
    w("/// <summary>")
    w("/// One Pod tunable as the contract declares it. <c>Name</c> is the kebab-case key used on the pipe; the firmware")
    w("/// clamps to <c>Min</c>..<c>Max</c> and starts on <c>Default</c>.")
    w("/// </summary>")
    w("public sealed record TunableDefinition(")
    w("    TunableKey Key, string Name, TunableGroup Group, TunableType Type, long Default, long Min, long Max, string Description);")
    w("")
    w("public static class TunableCatalog")
    w("{")
    w("    public static IReadOnlyList<TunableDefinition> All { get; } =")
    w("    [")
    for t in schema.tunables:
        w(f"        new(TunableKey.{t.pascal}, {csharp_string(t.kebab)}, TunableGroup.{t.group.capitalize()}, "
          f"TunableType.{t.type.upper()}, {t.default}, {t.min}, {t.max},")
        w(f"            {csharp_string(t.doc)}),")
    w("    ];")
    w("")
    w("    /// <summary>The value's size on the wire, or 0 for a type this contract does not define.</summary>")
    w("    public static int SizeOf(TunableType type) => type switch")
    w("    {")
    for size in sorted({s for s, _, _ in TUNABLE_TYPES.values()}):
        names = " or ".join(f"TunableType.{n.upper()}" for n, (s, _, _) in TUNABLE_TYPES.items() if s == size)
        w(f"        {names} => {size},")
    w("        _ => 0,")
    w("    };")
    w("}")

    return "\n".join(lines).rstrip() + "\n"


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

    emit_c_bulk(w, schema)

    w("#ifdef __cplusplus")
    w("}")
    w("#endif")
    w("")
    w(f"#endif // {guard}")

    return "\n".join(lines).rstrip() + "\n"


def c_literal(value: int, type_name: str) -> str:
    """A C literal of a tunable's value: unsigned types get a `u` suffix; INT32_MIN is spelled so it stays an int."""
    if type_name.startswith("u"):
        return f"{value}u"
    if value == -0x8000_0000:
        return "(-2147483647 - 1)"
    return f"({value})" if value < 0 else str(value)


def emit_c_bulk(w, schema: Schema) -> None:
    bulk = schema.bulk
    w("// ------------------------------------------------------------------------------------------------")
    w("// Bulk (Data) channel transfers (docs/root/05-interoperability.md §5.3)")
    w("// ------------------------------------------------------------------------------------------------")
    w("")
    w(f"#define AURIS_BULK_PACKET_SIZE {bulk.packet_size}u")
    w(f"#define AURIS_BULK_HEADER_SIZE {bulk_header_size(schema)}u")
    w(f"#define AURIS_TUNABLES_SET_MAX_LENGTH {tunables_set_max_length(schema)}u")
    w(f"#define AURIS_TUNABLES_ECHO_MAX_LENGTH {tunables_echo_max_length(schema)}u")
    w("")
    for ename, e in bulk.enums.items():
        prefix = f"AURIS_{pascal_to_snake(ename).upper()}"
        if e.doc:
            w(f"// {e.doc}")
        for v in e.values:
            w(f"#define {prefix}_{pascal_to_snake(v.name).upper()} 0x{v.value:02X}u")
        w("")

    w("// The value's size on the wire, or 0 for a type this contract does not define.")
    cases = " : ".join(
        f"((t) == AURIS_TUNABLE_TYPE_{n.upper()}) ? {s}u" for n, (s, _, _) in TUNABLE_TYPES.items())
    w(f"#define AURIS_TUNABLE_TYPE_SIZE(t) ({cases} : 0u)")
    w("")

    w("#pragma pack(push, 1)")
    w("typedef struct {")
    for f in bulk.header:
        underlying = f.type if f.type in PRIMITIVE_C else bulk.enums[f.type].underlying
        note = f" // see AURIS_{pascal_to_snake(f.type).upper()}_*" if f.type in bulk.enums else ""
        w(f"    {PRIMITIVE_C[underlying]} {pascal_to_snake(f.name)};{note}")
    w("} auris_bulk_header_t;")
    w("#pragma pack(pop)")
    w(f"_Static_assert(sizeof(auris_bulk_header_t) == {bulk_header_size(schema)}, \"auris_bulk_header_t size mismatch\");")
    w("")

    w("// ------------------------------------------------------------------------------------------------")
    w("// Pod tunables (docs/pod/09-runtime-tunables.md §9): the firmware clamps to these ranges and starts on these")
    w("// defaults. Each tunable's reasoning is beside it in the schema.")
    w("// ------------------------------------------------------------------------------------------------")
    w("")
    w(f"#define AURIS_TUNABLE_COUNT {len(schema.tunables)}u")
    w("")
    for t in schema.tunables:
        name = f"AURIS_TUNABLE_{t.name.upper()}"
        w(f"// {t.doc}")
        w(f"#define {name}_KEY 0x{t.key:04X}u")
        w(f"#define {name}_TYPE AURIS_TUNABLE_TYPE_{t.type.upper()}")
        w(f"#define {name}_DEFAULT {c_literal(t.default, t.type)}")
        w(f"#define {name}_MIN {c_literal(t.min, t.type)}")
        w(f"#define {name}_MAX {c_literal(t.max, t.type)}")
        w("")
    w("// Every tunable, in catalog order, for building tables: X(field, group, key, type, default, min, max)")
    w("#define AURIS_TUNABLES(X) \\")
    for i, t in enumerate(schema.tunables):
        end = " \\" if i < len(schema.tunables) - 1 else ""
        n = f"AURIS_TUNABLE_{t.name.upper()}"
        w(f"    X({t.name}, {t.group}, {n}_KEY, {n}_TYPE, {n}_DEFAULT, {n}_MIN, {n}_MAX){end}")
    w("")


def main() -> None:
    schema = load_schema(SCHEMA_PATH)
    validate(schema)

    CSHARP_OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    CSHARP_OUTPUT.write_text(emit_csharp(schema), encoding="utf-8", newline="\n")
    print(f"wrote {CSHARP_OUTPUT.relative_to(REPO_ROOT)}")

    CSHARP_BULK_OUTPUT.write_text(emit_csharp_bulk(schema), encoding="utf-8", newline="\n")
    print(f"wrote {CSHARP_BULK_OUTPUT.relative_to(REPO_ROOT)}")

    C_OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    C_OUTPUT.write_text(emit_c(schema), encoding="utf-8", newline="\n")
    print(f"wrote {C_OUTPUT.relative_to(REPO_ROOT)}")


if __name__ == "__main__":
    main()
