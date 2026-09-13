# Stable audio-endpoint identity

Resolved (2026-09-13) — see `src/Auris.Service/CLAUDE.md` §17 for the
consolidated audio endpoint identity design: a Service-generated GUID,
matched on rediscovery through a three-tier cascade (hardware serial →
Container ID → FriendlyName, each + Flow), with any ambiguous match at any
tier falling through rather than guessing.

Original open questions, now closed:
- [x] **What's stable across replug vs. driver reinstall/port change** —
      answered per-tier: a genuine USB `iSerialNumber` (via
      `PKEY_Device_InstanceId`) is stable across all of that; Container ID
      only if the device has one; FriendlyName is the fragile fallback
      (§17.3).
- [x] **Right persisted identity key** — a Service-generated GUID, not the
      raw endpoint ID, hardware ID, or Container ID directly (§17.1).
- [x] **Reconciliation heuristic on identity change** — the three-tier
      cascade itself; two or more candidates at any tier falls through to
      the next tier, or to "treat as new" at the weakest one — confirmed by
      the user 2026-09-13 as the right call "for any strategy we'll use"
      (§17.2).
- [x] **Audio-groups interaction** (`src/Auris.Service/CLAUDE.md` §3.13) —
      still deferred until that feature itself is designed; a group's
      identity would layer on top of this per-endpoint GUID, not replace
      it. Not re-opened by this resolution.

**Not yet implemented** — see docs/clipboard/core-audio-backend.md for the
full implementation/verification checklist, including whether the
Logitech G635/G633s test device actually exposes a genuine hardware serial
(§17.3's premise, unverified against real hardware).
