# 14. Open Items

Only what is still open. A decided item is removed and its decision written into the owning section; decided-but-unbuilt work is [§15.6](15-implementation.md).

## Unverified on hardware

- **`ShutdownPhaseHints` with more than one Pod** ([§8](08-shutdown.md)): one Pod measured 2026-10-10, far inside every hint; a multi-Pod stop is still owed before tightening them.
- **A driver reinstall with a paired endpoint**, the one live Core Audio check not run (unplug, disable, rename, port move and service-account volume/mute passed 2026-10-01). Expected: the slot-free `…ByFormFactor` tiers recognise it ([§17.2](17-audio-endpoint-identity.md)).

## Undecided

- **Debug bridge and the Bulk data channel**: whether/how the debug pipe mirrors the reserved Bulk channel ([root §5.3](../root/05-interoperability.md)). Deprioritised 2026-09-14: it must be a fully parallel channel mirroring the real Bulk pipe — a separate pipe/interface pair, not threaded through the Interrupt-channel logic — and is decided when Bulk work actually starts. Nothing in the current bridge blocks it.
- **Virtual Pod GUI**: a window that draws the emulated screen and sends touch, as a client of the control pipe ([§9.1, §9.3](09-debug-bridge.md)) — no logic of its own, so it costs only the drawing. Decided after the emulator has been in use (user, 2026-10-10).
- **Debug-pipe handshake timeout** ([§16.2](16-pod-protocol.md)): its ~10 min default was chosen for a `Handshake` typed by hand at the old Virtual Pod console, retired 2026-10-10; Virtual Pod and the test client now answer in milliseconds. Whether it should come down to the USB value.
- **Reconnect-pod, automatically or from the Pod**: `reconnect-pod` (built 2026-09-30, [§15.4](15-implementation.md)) recovers a Pod that wrongly concluded Service is gone, on the user's request. Nothing on this side can tell that state from a healthy idle Pod without polling, and every `HandshakeRequest` is a session boundary on the Pod (resets flags, swallows an open bracket), so an automatic probe is not free. A Pod-side "tap to reconnect" would need a protocol message.
- **Audio bundles** — one Pod driving several mirrored cards ([§3.13](03-macro-architecture.md)): future feature, not planned; its policy questions are listed there.
- **Selective per-property echo suppression** via Core Audio's `EventContext` GUID ([§3.14](03-macro-architecture.md)): future, not planned; needs a wire `Kind` field on change brackets.
- **Reconciliation UX for ambiguous audio matches** ([§17.5](17-audio-endpoint-identity.md)).
- **Nexus's own Dev-Release behaviour** ([§18.3](18-release-variants.md)).

## Known test flake

- `PairingFlowTests.PodReconnect_ResumesPairWithFreshSync` failed once under full-suite load (2026-09-21) and has passed every run since; unexplained, apparently unrelated.
