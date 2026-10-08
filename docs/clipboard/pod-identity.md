Pod identity: what makes a board an Auris Pod — plan
Belongs to: root §5.8 and §9, service §3.7 and §23, pod §10, nexus §5 and §11.

## Decisions (user, 2026-10-08)

1. **A board is an Auris Pod when its flash holds a valid Auris image**, not because its serial is in `state.json`.
   - Marker: new firmware declares USB VID/PID `1209:4155` in its binary info. Images from 0.6.0 onward are also recognised by the
     SDK's program name `auris_pod`, permanently. The name fallback is unverified: check a published 0.6.0 image.
   - A valid image in **either** slot counts. A failed update must always leave a bootable image (the A/B try-before-you-buy rules already guarantee this).
   - Dev-Release and normal firmware declare the **same** pair.
2. **The §5.8 rule stays**: a loader whose serial is not saved is never read outside Pod Creator detection.
3. **A loader, by case:**

   | Serial | Image | Pods list / dashboard | Pod Creator |
   |---|---|---|---|
   | saved | valid | the Pod shown in its loader ("updating mode"), on the dashboard too; firmware tab offers a reinstall | "Auris Pod", behind "show existing Pods" |
   | saved | none | the Pod stays **disconnected**, with no hint (the board may now be another device) | plain board, listed by default |
   | not saved | valid | not shown | "Auris Pod", behind the filter |
   | not saved | none | not shown | plain board, listed by default |

   An erased Pod is no longer a Pod: it comes back only through Pod Creator. This overrides the old "loader never on the dashboard" line.
4. **Every Pod is saved at its first handshake**, configured or not, so "known" means it has connected to this PC at least once.
5. **Forget (option a)**: clears pairing, name and per-Pod overrides, and removes the Pod from `state.json` **at once**, also when it's connected. A connected Pod stays in Service's memory (still listed, reset) until it disconnects, then goes. A Pod still connected at the next Service start, or plugged in again, re-registers at its handshake. Nothing is left pending at shutdown, so a crash or power loss can't leave a half-done Forget. No eject, and no blocklist.
6. Wording ("updating mode" vs "updating", Pod Creator labels) is deferred; the logic comes first.

## Steps

Contract-first, then Pod → Service → Nexus. Each step leaves the build and tests green.

### 1. Docs — written 2026-10-08
- root §5.8: rewrite the "Candidates" bullet and the `pod-detection-changed` contract (see step 3), and add the identity rule and the case table. root §9: delete the open item once its outcome is written.
- service §23.4: a known Pod's loader is read to check its image before it's shown in its loader. service §3.7: Pods are persisted from first handshake; Forget's new meaning.
- pod §10: the binary-info marker and why it's there.
- nexus §5 and §11: the Pods list and dashboard show the loader state; Pod Creator's labels and filter follow the image.

### 2. Pod firmware — wire format approved (user, 2026-10-08)
Declare the pair as binary info, readable by any tool (`picotool info` shows it too). Proposal:
`bi_decl(bi_int(BINARY_INFO_MAKE_TAG('A','U'), AURIS_BI_ID_USB_ID, 0x12094155))`, with the values coming from one header that `usb_descriptors.c` shares so they can't drift.
- Pros: Auris's own tag, so it can't clash with SDK entries; one 32-bit value is trivial to parse; costs a few bytes.
- Cons: the ID is ours, a new append-only constant to keep stable forever.
- Alternative: two SDK `bi_int`s under the RP tag with SDK-unused IDs. Rejected: it squats on Raspberry Pi's namespace.
- Changelog entry in `src/Auris.Pod/CHANGELOG.md` (none user-visible beyond "recognised by Auris Pod Creator").

### 3. Auris.Contracts
- `PicobinImage`: `ReadAurisIdentity(...)` → the declared pair or the `auris_pod` program name; plus `ImageDef` validity (present, executable).
- `PodCandidate`: replace `IsKnownPod` with `PodVersion` (string?, null = no Auris image). Service and Nexus ship together, so a straight replace is safe.
- Unit tests on a real 0.6.0 and a new image (fixtures), and on a non-Auris image.

### 4. Auris Service
- **Image check (new)**: `PodImageProbe` reads each slot's start through the loader, then follows the binary-info pointers with targeted reads. It never reads a whole slot.
  - **Risk**: binary-info entries can point anywhere in the image. Targeted reads keep it to a few KB per slot; a full-slot read costs ~4.6 s/slot at 2.3 s/MB. Measure on the Pod.
- `PodSetupManager.Read`: run the probe beside the flash-size read and fill `PodVersion`; drop the `state.json` test.
- `Orchestrator.OnLoaderPresenceChanged` / `DeviceRegistry`: for a **saved** serial, show `InLoader` only when the probe finds an image; otherwise leave the Pod disconnected. An update that takes the Pod into its loader still shows `Updating`, with no probe.
- Persistence: a Pod is persisted from its first handshake (an additive record: serial only, schema minor bump). An in-memory `IsRegistered` flag is set at handshake and is part of `IsPersisted`. `Forget` clears it with the rest and flushes, so the file loses the record immediately. `PruneEphemeral` then drops the in-memory entry at departure, as today. The next handshake sets the flag again.
- Erase warning: `setup-pod` logs "reinstalling a Pod" from the image, not from `state.json`.
- Tests: `PodSetupFlowTests` (labels by image, not by `state.json`), loader-arrival cases from the table, Forget connected/disconnected, first-handshake persistence.

### 5. Auris Nexus
- `PodSetupDialog` and `PodCreationBoards`: the filter and icon from `PodVersion`; the erase warning about Pod settings only for an Auris image.
- Dashboard: nothing to do — it already shows every status but `Disconnected`, `InLoader` included; the change is Service's (an erased Pod no longer becomes `InLoader`).
- Strings: placeholders only for now (decision 6), Italian kept in step.
- Changelog `## [Unreleased]` in `CHANGELOG.md`: Pod Creator recognises Pods by their firmware; Forget's new behaviour.

### 6. Verification
- Unit tests above, plus `dotnet test` for the whole solution.
- On a real Pod (not on this PC: no Pod attached): BOOTSEL on a saved Pod (updating mode, dashboard); the same board erased (disconnected; plain board in Creator); a Pod from another PC in Creator; 0.6.0 recognised by name; probe timing; Forget while connected, then unplug.

### Commits
One per step (docs; `feat(pod)`; `feat(contracts)` folded into service; `feat(service)`; `feat(nexus)`). Only on your go-ahead for each.
