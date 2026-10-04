# 19. Per-Pod Tunable Overrides (implemented 2026-09-21, except delivery)

The concrete shape of [§18.2](18-release-variants.md)'s per-Pod half. A Pod's timing values are the Pod's own, compiled into its firmware, and it **normally runs on them with nothing sent to it**; what Service holds is an optional override a developer deliberately saved for one unit. Everything here is `#if AURIS_DEV_TOOLS`.

## 19.1 The Catalog and Its Storage

`PodTunableCatalog` (`Pods/PodTunables.cs`) declares the three overridable values, mirroring `src/Auris.Pod/src/tunables.c`:

| Key | Pod default | Meaning |
|---|---|---|
| `resync-timeout-ms` | 2000 | How long the Pod waits for Service's resync when its own `ChangeEnd` never reached the host |
| `service-stall-timeout-ms` | 1000 | How long a frame may sit in flight before the Pod concludes nobody is reading it |
| `resync-grace-ms` | 400 (250 until 2026-09-25) | How long the Pod waits for something it has reason to expect immediately, after the prompting frame was delivered |

Range is 200–10000 ms, the same bounds the firmware clamps to. **Service rejects an out-of-range value rather than clamping it**: clamping silently hands a developer a different number than the one they typed, which [§18.2](18-release-variants.md) rules out; refusing tells them.

The defaults above are **reported, never used**. Service does not compare an override against them, against `change-timeout-ms`, or against anything else — [§18.2](18-release-variants.md)'s "Service never correlates its own values with a Pod's" is a property of this code, not an aspiration. They exist so a developer can see what an override departs from. Their one cost is that they are a copy of a figure owned by the firmware, and a firmware change moves them out of step; the only consequence is a stale number on screen, which is why the copy is acceptable here and a copy of `change-timeout-ms` on the Pod is not (`tunables.h` explains that asymmetry from the other side).

`PodTunables` is a record of three nullable `ushort`s, null meaning "nothing saved", and it is both the in-memory shape on `PodEntry` and the persisted one on `PersistedPod` — one record rather than a domain/persistence pair that could only ever be identical. It is **kept per Pod, on the PC, keyed by serial** ([§18.2](18-release-variants.md)): a Pod moved to another machine arrives carrying none of it. An override counts as a saved attribute under [§6.1](06-entity-lifecycle.md), so a Pod that has one survives absence, and `forget` drops it with everything else. Adding the field is `state.json` **2.2**, an additive minor bump ([§3.7](03-macro-architecture.md)) — every Pod that has no override serialises no `tunables` at all, which is almost all of them.

## 19.2 Delivery: Not Implemented

Nothing carries an override to a Pod. Delivery is the whole set, over the Bulk data channel, after the link is established and the initial `StateSync` has gone out ([§16.6](16-pod-protocol.md), [root §5.3](../root/05-interoperability.md), [pod §9.2](../pod/09-runtime-tunables.md)) — and that channel has no application logic behind it on either side. `set-pod-tunable` therefore says so in its reply, and `PodTunableInfo.Delivered` is `false` everywhere, rather than a saved override looking like an applied one.

This is the expected steady state rather than a defect in the feature: both sides sit on defaults that agree by construction (Service's `change-timeout-ms` of 1500 ms against the Pod's `resync_timeout_ms` of 2000 ms, the notch [§16.6](16-pod-protocol.md) wants), so nothing needs sending until someone deliberately tunes a unit. What is missing is the last step of a path that is otherwise complete: the values are declared, validated, saved, reloaded and reported.
