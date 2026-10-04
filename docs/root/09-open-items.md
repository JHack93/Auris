# 9. Ecosystem Open Items

Cross-cutting items still open, each with where it will be decided. A decided item is removed and its decision written into the owning document. Component open lists: [service §14](../service/14-open-items.md), [pod §8](../pod/08-open-product-decisions.md), [nexus §13](../nexus/13-open-items.md), [setup §10](../setup/10-open-items.md).

## Open

- **Initialising a factory-new Waveshare board as an Auris Pod** (user, 2026-10-03): something in the repo that installs a blank RP2350 board's first firmware and prepares it — partition table and slots included ([§5.7](05-interoperability.md)) — so the ecosystem recognises and manages it from then on. Intended use: connect a blank board, start the tool, pick a firmware version from the published Pod releases, and the tool does everything until the board restarts as an Auris Pod. Until then the board is not an Auris device, and Auris Service never touches a loader whose serial it does not know. Undesigned: the tool's form (a `tools/` script, a Dev-Release command, a step of Auris Setup), and whether it writes the A/B layout directly or flashes the flat layout and lets the first update migrate it ([pod §10.4](../pod/10-firmware-update.md)) → a future Pod session.
- **Major `state.json` migration** on upgrade: undesigned on purpose until the first major bump; until then every change stays additive → [setup §10](../setup/10-open-items.md).
- **Normal/Dev installation coexistence** on one machine → [setup §10](../setup/10-open-items.md), [service §18.3](../service/18-release-variants.md). Moot during beta, where only the Dev variant is released.
- **Auris's own licence** is not chosen; the repo goes public at v1.0.0 (no `LICENSE` file yet, [nexus §5.8](../nexus/05-screens.md)). Signing then moves to SignPath ([setup §9](../setup/09-code-signing.md)).
- **Control-channel catalog growth** beyond today's set is ongoing work, always through the `tools/protocol-gen/` schema (append-only IDs, enforced) → [service §16.1](../service/16-pod-protocol.md).

## Settled — do not reopen by accident

- **Downgrading a Pod's firmware is unsupported** (user, 2026-10-03): only upgrades are offered, and Auris Service refuses an image that is not try-before-you-buy, which every firmware up to 0.5.0 is not. Releases before 1.0.0 are pre-releases nobody is expected to go back to.
- **PC and Pod releases are not coupled**; compatibility comes from keeping both up to date, not from version negotiation ([§5.6, §5.7](05-interoperability.md)).
