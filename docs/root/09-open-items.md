# 9. Ecosystem Open Items

Cross-cutting items still open, each with where it will be decided. A decided item is removed and its decision written into the owning document. Component open lists: [service §14](../service/14-open-items.md), [pod §8](../pod/08-open-product-decisions.md), [nexus §13](../nexus/13-open-items.md), [setup §10](../setup/10-open-items.md).

## Open

- **A Dev-Release Pod on a normal installation, and the reverse** (user, 2026-10-06): firmware updates and Pod setup ([§5.8](05-interoperability.md)) offer only the channel matching the Nexus build ([nexus §11](../nexus/11-updates.md)); what a normal installation offers a Pod running dev firmware (and vice versa) is undecided → its own session.
- **What makes a board an Auris Pod is the firmware it holds, not `state.json`** (user, 2026-10-08). Today the setup "known Pod" flag means only that the serial is a saved Pod ([§5.8](05-interoperability.md), `PodSetupManager.Read`). As a result, a saved Pod whose flash was erased is labelled a Pod in Auris Pod Creator, hidden behind "show existing Pods", and its loader is still treated as that Pod in its loader ([service §23](../service/23-pod-firmware-update.md)). What the user wants instead:
  - In Auris Pod Creator, a board in its loader without a valid Auris image is a plain board, listed by default, even when its serial is a saved Pod.
  - A board in its loader that holds an Auris image is an Auris Pod, even if this Service has never seen it (for example, flashed on another PC).
  - A saved Pod whose board is broken (erased, or a failed update) stays in the Pods list, greyed out as not responding, never as *updating*. Its serial lets unfinished work resume: while that board is in its loader, the Pod's firmware tab still offers to install a firmware on it. The loader shows only on that Pod's page and its card in the Pods list, never on the dashboard.
  - Service tells an Auris image by the USB VID/PID it declares. Today that pair exists only inside the firmware's device descriptor (`usb_descriptors.c`), not as binary info, so the firmware must declare it (`bi_decl`) for Service to read it from flash through the loader. Images that don't declare it yet (0.6.0 onward) need a decision: a one-time fallback, or treated as plain boards.
  - Open:
    - Which slot counts: the one the boot ROM would boot, or any valid slot.
    - Whether the Dev-Release and normal firmware declare different pairs (ties to the item above).
    - Recognising a Pod that this Service has never seen, in its loader, outside detection means reading every `2E8A:000F` loader. That conflicts with §5.8's rule that other RP2350 boards never cost anything outside detection. Either keep that rule (such a board is recognised only in detection or once it boots Auris) or drop it.
    - How the saved Pod's entry and Pod Creator's candidate list share one board in its loader.
    - Where the check runs: Pod Creator already opens each candidate's loader to read its flash size, so the image check could ride that read. The candidate's "known Pod" field and the "show existing Pods" filter then need to mean "holds an Auris image", and the erase warning about Pod settings follows that meaning, not `state.json`.
    - What the Pod Creator labels a board that holds an Auris image but isn't saved here, and one that is saved but holds none.
  - Decide with the Pod, Service and Nexus sides → its own session.
- **Major `state.json` migration** on upgrade: undesigned on purpose until the first major bump; until then every change stays additive → [setup §10](../setup/10-open-items.md).
- **Normal/Dev installation coexistence** on one machine → [setup §10](../setup/10-open-items.md), [service §18.3](../service/18-release-variants.md). Moot during beta, where only the Dev variant is released.
- **Auris's own licence** is not chosen; the repo goes public at v1.0.0 (no `LICENSE` file yet, [nexus §5.8](../nexus/05-screens.md)). Signing then moves to SignPath ([setup §9](../setup/09-code-signing.md)).
- **Control-channel catalog growth** beyond today's set is ongoing work, always through the `tools/protocol-gen/` schema (append-only IDs, enforced) → [service §16.1](../service/16-pod-protocol.md).

## Settled — do not reopen by accident

- **Downgrading a Pod's firmware is unsupported** (user, 2026-10-03): only upgrades are offered, and Auris Service refuses an image that is not try-before-you-buy, which every firmware up to 0.5.0 is not. Releases before 1.0.0 are pre-releases nobody is expected to go back to.
- **PC and Pod releases are not coupled**; compatibility comes from keeping both up to date, not from version negotiation ([§5.6, §5.7](05-interoperability.md)).
