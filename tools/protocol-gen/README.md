# Protocol Generator

The single source of truth for the Pod ↔ Service protocol ([root §5.4](../../docs/root/05-interoperability.md)). `schema/control_protocol.yaml` describes the message catalog, IDs, fields and constants, including `protocol_version`. `generate.py` generates both sides from that schema; neither is ever written by hand:

- `src/Auris.Contracts/Protocol/ControlMessages.g.cs` (C#, used by Auris Service and Auris Nexus)
- `src/Auris.Pod/generated/auris_protocol.h` (C, used by the firmware)

## When to run it

By hand, whenever `schema/control_protocol.yaml` changes. It is not hooked into the build (CMake and MSBuild stay decoupled, [root §5.4](../../docs/root/05-interoperability.md)), and the generated output is committed.

```
pip install pyyaml   # once
python tools/protocol-gen/generate.py
```

After regenerating: `dotnet build Auris.slnx` (must stay at 0 warnings) and rebuild `src/Auris.Pod` to check both sides still compile. If the change alters the wire format, bump `protocol_version` in the schema: Service treats any mismatch as an incompatible Pod ([root §5.6](../../docs/root/05-interoperability.md)).

## Removing a message

IDs are allocated append-only ([service §16.1](../../docs/service/16-pod-protocol.md)): a retired ID is never handed out again. So a message is never simply deleted. It moves to the schema's `retired:` list with its old ID, name, the date and a note. The generator refuses:

- a message using a retired ID, or a retired message's name;
- the same ID retired twice;
- an ID that the committed C# output still lists but the schema no longer has, and that isn't in `retired:`. That output is the record of what the last run handed out, so a plain deletion can't slip through.

If that C# file exists but no ID can be read from it, the generator stops too: the output format changed and the parser in `previously_generated_ids()` must follow, or the deletion check would silently stop working.

It also checks that IDs fall in their direction's range (Service→Pod `0x01–0x7F`, Pod→Service `0x81–0xFF`) and that IDs and names are unique.

## Tests

`test_generate.py` covers these rules, standard library only. Run it after changing `generate.py`:

```
cd tools/protocol-gen
python -m unittest
```

## What it does not cover yet

- The stability rule for the pinned messages (`HandshakeRequest`/`Handshake`/`HandshakeRejected`, [service §16.2](../../docs/service/16-pod-protocol.md), and `EnterLoader`/`EnterLoaderAck`, [service §23.1](../../docs/service/23-pod-firmware-update.md)). It does not detect a pinned field being reordered against an earlier schema.
- Any automatic check in CI that the generated output matches the schema.
