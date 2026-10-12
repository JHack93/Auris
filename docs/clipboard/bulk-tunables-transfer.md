Bulk channel: tunables transfer — handover (2026-10-13)
Belongs to: root §5.3.1 (the contract, written), pod §2.3/§9.2, service §16.8/§19, nexus §13 (open item for step 5).

Decided with the user 2026-10-12 and now written into the chapters above; this file only tracks the remaining steps.
Delete it once step 7 is done.

## Done

1. **Schema + generator** — commit `84bb1ef`. `bulk:` and `tunables:` sections, protocol 5, append-only checks for kinds and keys.
2. **Firmware** + 3. **Virtual Pod port and debug bridge data pipe** — commit `5b9855e`. Hardware-checked with the test bench (pod §2.3, §11.4).
4. **Service** — the commit after this file's update. Transfer in `PodLink`'s session, `Configuring` state, re-introduction on every exit, WinUSB Bulk pipes, debug-bridge data pipe hub, `state.json` 2.3, `get/set/reset-pod-tunable` on the contract catalog, two Developer settings, 6 flow tests. Checked live with a dev Service against the real Pod over WinUSB (service §16.8).

## Remaining

5. **Nexus (Dev tab only)** — see nexus §13's item. Editor for all 16 tunables from `PodTunableInfo` (grouped by `Group`: link / input), clamp typed values to `Min`/`Max`, show saved vs. `Adopted`, `Delivered`, `Detail`; refresh on `pod-changed`; drop the "not delivered yet" footer string; `UiText.resx` + string contract; CDP screenshot check (nexus Debug CDP rig).
6. **Hardware test, end to end with a person**: Dev-Release firmware + dev Service + Nexus. Still unseen: the "Configuring…" view on the panel (hold it visible by stopping the transfer short, e.g. bench `raw` with a header promising more than sent); a save while the user drags the arc (gesture dropped, arc back on the confirmed value, no stray volume); a save with the settings panel open (panel closes, settings committed); an override that is felt (`arc-change-rate` 900, `slide-settle-px-s` 300 vs 9000); unplug and kill-Service mid-transfer.
7. **Docs close-out**: nexus §7.2 (Debug tab as rebuilt), nexus §13 item removed, root/pod/service already aligned 2026-10-13; delete this file.

## State of the machines (main PC, 2026-10-13)

- The real Pod (serial `716F4DA814D79F65`) runs the step-2 Dev-Release firmware, protocol 5, in slot 0 (confirmed). The installed `AurisService` is the released 0.11.0-beta.1, protocol 4: it rejects this Pod ("Update firmware" on the Pod) until a Service with step 4 is installed. Slot 1 still holds the previous 0.11.0 image.
- The dev data directory's `state.json` holds overrides `arc-change-rate` 900 and `slide-settle-px-s` 9000 for that Pod from the live check; clear them with `reset-pod-tunable --serial 716F4DA814D79F65` on the dev Service.
- Nothing is released: firmware and PC changelogs have `[Unreleased]` entries; firmware and PC must ship together (protocol 5).
