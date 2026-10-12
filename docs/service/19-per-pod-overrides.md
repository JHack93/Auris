# 19. Per-Pod Tunable Overrides (implemented 2026-09-21, delivered since 2026-10-13)

The concrete shape of [§18.2](18-release-variants.md)'s per-Pod half. A Pod's tunables are the Pod's own, compiled into its firmware, and it **normally runs on them**; what Service holds is an optional override a developer deliberately saved for one unit. The commands are `#if AURIS_DEV_TOOLS`.

## 19.1 The Catalog and Its Storage

**The catalog is the protocol contract's** (`TunableCatalog`, generated into `Auris.Contracts` from `tools/protocol-gen/schema/control_protocol.yaml`, [root §5.4](../root/05-interoperability.md)): every Pod tunable — 16 as of protocol 5 — with its stable key, pipe name (`arc-change-rate`), firmware group (`link` timing, `input` calibration), wire type, default and range. Service keeps no copy of any of it; until 2026-10-12 it declared three timing values by hand, mirroring `tunables.c`, and that copy is gone. The reasoning behind each number is beside it in the schema.

**Service rejects a value outside the key's range rather than clamping it**: clamping silently hands a developer a different number than the one they typed, which [§18.2](18-release-variants.md) rules out; refusing tells them. Nexus validates against the same ranges before sending. The Pod clamps again and its echo is what is shown as adopted (§19.2).

Defaults are **reported, never used**: Service does not compare an override against them, against `change-timeout-ms`, or against anything else — [§18.2](18-release-variants.md)'s "Service never correlates its own values with a Pod's" is a property of this code, not an aspiration.

`PodTunables` (`Pods/PodTunables.cs`) is the set of overrides by contract key, empty meaning "nothing saved", and both the in-memory shape on `PodEntry` and the persisted one on `PersistedPod`. It is **kept per Pod, on the PC, keyed by serial** ([§18.2](18-release-variants.md)): a Pod moved to another machine arrives carrying none of it. An override counts as a saved attribute under [§6.1](06-entity-lifecycle.md), so a Pod that has one survives absence, and `forget` drops it with everything else. In `state.json` it is an object of pipe name → value, written in catalog order: schema **2.3** (additive). 2.2 stored three camel-case timing fields, which are still read; a name this build does not know is skipped.

## 19.2 Delivery

Over the Bulk data channel, as the whole set ([root §5.3.1](../root/05-interoperability.md), [§16.8](16-pod-protocol.md)): right after every compatible handshake of a Dev-Release Service, and at once on `set-pod-tunable` / `reset-pod-tunable` for a connected Pod. Every save is a full transfer — the tunables it leaves out return to their defaults on the Pod — and a reply says whether it was sent or waits for the Pod's next connection.

`get-pod-tunable` reports, per tunable, the saved value, the contract's default/range/group, the value the Pod's last echo this session says it **adopted**, **`delivered`** (the last transfer was answered `Ok` and nothing was saved since), and **why** the last transfer did not deliver (no reply, the Pod refused the set, entries it skipped). What the Pod adopted is forgotten when its session ends: it held the values in RAM only. A Pod with no Data channel (the simulated ones, a debug-bridge client without its data pipe) gets no transfer and reports nothing adopted.

This is still not the steady state of a normal installation: both sides run on defaults that agree by construction (Service's `change-timeout-ms` of 1500 ms against the Pod's `resync_timeout_ms` of 2000 ms, the notch [§16.6](16-pod-protocol.md) wants), and a normal release sends nothing at all.
