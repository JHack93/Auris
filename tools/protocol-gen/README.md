# Protocol Generator

The single source of truth for the Pod ↔ Service protocol ([root §5.4](../../docs/root/05-interoperability.md)). `schema/control_protocol.yaml` describes three catalogs under one `protocol_version`:

- the control channel's messages: IDs, fields and constants;
- the Bulk channel's transfers (`bulk:`): the header every transfer opens with, the transfer kinds, and their status and value enums;
- the Pod tunables (`tunables:`): each one's key, firmware group, wire type, default and range, with the reasoning behind the number beside it.

`generate.py` generates both sides from that schema; neither is ever written by hand:

- `src/Auris.Contracts/Protocol/ControlMessages.g.cs` and `BulkProtocol.g.cs` (C#, used by Auris Service and Auris Nexus)
- `src/Auris.Pod/generated/auris_protocol.h` (C, used by the firmware: all three catalogs, including an `AURIS_TUNABLES(X)` list for building tables)

## When to run it

By hand, whenever `schema/control_protocol.yaml` changes. It is not hooked into the build (CMake and MSBuild stay decoupled, [root §5.4](../../docs/root/05-interoperability.md)), and the generated output is committed.

```
pip install pyyaml   # once
python tools/protocol-gen/generate.py
```

After regenerating: `dotnet build Auris.slnx` (must stay at 0 warnings) and rebuild `src/Auris.Pod` to check both sides still compile. If the change alters the wire format, bump `protocol_version` in the schema: Service treats any mismatch as an incompatible Pod ([root §5.6](../../docs/root/05-interoperability.md)). **Any change to the tunables catalog bumps it too** — a tunable, a type, a default or a range — so a Pod and a PC never disagree on the catalog.

## Removing a message, a kind or a tunable

Message IDs, Bulk kinds and tunable keys are all allocated append-only ([service §16.1](../../docs/service/16-pod-protocol.md)): a retired one is never handed out again. So none is ever simply deleted. It moves to its retired list — `retired:`, `bulk.retired_kinds:` or `retired_tunables:` — with its old ID, name, the date and a note. The generator refuses:

- an entry using a retired ID, or a retired entry's name;
- the same ID retired twice;
- an ID that the committed C# output still lists but the schema no longer has, and that isn't retired. That output is the record of what the last run handed out, so a plain deletion can't slip through.

If `ControlMessages.g.cs` exists but no message ID can be read from it, the generator stops too: the output format changed and the parser in `read_generated_enum()` must follow, or the deletion check would silently stop working. For kinds and keys, the round-trip test in `test_generate.py` catches the same thing.

It also checks that IDs and kinds fall in their direction's range (Service→Pod `0x01–0x7F`, Pod→Service `0x81–0xFF`), that IDs, kinds, keys and names are unique, and that each tunable's range fits its type and holds its default.

## Tests

`test_generate.py` covers these rules, standard library only. Run it after changing `generate.py`:

```
cd tools/protocol-gen
python -m unittest
```

## What it does not cover yet

- The stability rule for the pinned messages (`HandshakeRequest`/`Handshake`/`HandshakeRejected`, [service §16.2](../../docs/service/16-pod-protocol.md), and `EnterLoader`/`EnterLoaderAck`, [service §23.1](../../docs/service/23-pod-firmware-update.md)). It does not detect a pinned field being reordered against an earlier schema.
- Any automatic check in CI that the generated output matches the schema.
