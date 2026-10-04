# 14. Open Items

Only what is still open. A decided item is removed and its decision written into the owning section; decided-but-unbuilt work is [§15.6](15-implementation.md).

## Unverified on hardware

- **The vetoed query-remove branch** ([§3.2](03-macro-architecture.md)): a removal vetoed by someone else after we released the handle must reopen the device. Logic is unit-tested through the `IUsbPodDeviceHandle` seam; no natural trigger has been found on hardware, and it has the worst failure mode (a Pod dead until replugged).
- **`ShutdownPhaseHints`** ([§8](08-shutdown.md)): guessed, never measured. Ready to do on an installed Service: watch the System log for a wait-hint overrun during a real stop, ideally with more than one Pod.
- **A driver reinstall with a paired endpoint**, the one live Core Audio check not run (unplug, disable, rename, port move and service-account volume/mute passed 2026-10-01). Expected: the slot-free `…ByFormFactor` tiers recognise it ([§17.2](17-audio-endpoint-identity.md)).

## Undecided

- **Debug bridge and the Bulk data channel**: whether/how the debug pipe mirrors the reserved Bulk channel ([root §5.3](../root/05-interoperability.md)). Deprioritised 2026-09-14: it must be a fully parallel channel mirroring the real Bulk pipe — a separate pipe/interface pair, not threaded through the Interrupt-channel logic — and is decided when Bulk work actually starts. Nothing in the current bridge blocks it.
- **Virtual Pod GUI** (slider/mute mirroring the Pod's controls, automating replies like `Handshake`) beyond the console REPL ([§9](09-debug-bridge.md)). Not urgent.
- **Reconnect-pod, automatically or from the Pod**: `reconnect-pod` (built 2026-09-30, [§15.4](15-implementation.md)) recovers a Pod that wrongly concluded Service is gone, on the user's request. Nothing on this side can tell that state from a healthy idle Pod without polling, and every `HandshakeRequest` is a session boundary on the Pod (resets flags, swallows an open bracket), so an automatic probe is not free. A Pod-side "tap to reconnect" would need a protocol message.
- **Audio bundles** — one Pod driving several mirrored cards ([§3.13](03-macro-architecture.md)): future feature, not planned; its policy questions are listed there.
- **Selective per-property echo suppression** via Core Audio's `EventContext` GUID ([§3.14](03-macro-architecture.md)): future, not planned; needs a wire `Kind` field on change brackets.
- **Reconciliation UX for ambiguous audio matches** ([§17.5](17-audio-endpoint-identity.md)).
- **Normal/Dev coexistence and Nexus's own Dev-Release behaviour** ([§18.3](18-release-variants.md)).

## Known test flake

- `PairingFlowTests.PodReconnect_ResumesPairWithFreshSync` failed once under full-suite load (2026-09-21) and has passed every run since; unexplained, apparently unrelated.
