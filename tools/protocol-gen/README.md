# Protocol Generator

The single source of truth for the Pod ↔ Service protocol (root `CLAUDE.md` §5.4). `schema/control_protocol.yaml` describes the message catalog, IDs, fields and constants, including `protocol_version`. `generate.py` generates both sides from that schema; neither is ever written by hand:

- `src/Auris.Contracts/Protocol/ControlMessages.g.cs` (C#, used by Auris Service and Auris Nexus)
- `src/Auris.Pod/generated/auris_protocol.h` (C, used by the firmware)

## When to run it

By hand, whenever `schema/control_protocol.yaml` changes. It is not hooked into the build (CMake and MSBuild stay decoupled, root `CLAUDE.md` §5.4), and the generated output is committed.

```
pip install pyyaml   # once
python tools/protocol-gen/generate.py
```

After regenerating: `dotnet build Auris.slnx` (must stay at 0 warnings) and rebuild `src/Auris.Pod` to check both sides still compile. If the change alters the wire format, bump `protocol_version` in the schema: Service treats any mismatch as an incompatible Pod (root `CLAUDE.md` §5.6).

## What it does not cover yet

- The append-only ID rule. The generator checks that IDs fall in their direction's range (Service→Pod `0x01–0x7F`, Pod→Service `0x81–0xFF`) and that IDs and names are unique. Nothing records a *retired* ID, so a reused one goes unnoticed (`src/Auris.Service/CLAUDE.md` §16.1).
- The stability rule for the pinned messages (`HandshakeRequest`/`Handshake`/`HandshakeRejected`, `src/Auris.Service/CLAUDE.md` §16.2). It does not detect a pinned field being reordered against an earlier schema.
- Any automatic check in CI that the generated output matches the schema.
