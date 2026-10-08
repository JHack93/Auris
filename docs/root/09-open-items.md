# 9. Ecosystem Open Items

Cross-cutting items still open, each with where it will be decided. A decided item is removed and its decision written into the owning document. Component open lists: [service §14](../service/14-open-items.md), [pod §8](../pod/08-open-product-decisions.md), [nexus §13](../nexus/13-open-items.md), [setup §10](../setup/10-open-items.md).

## Open

- **A Dev-Release Pod on a normal installation, and the reverse** (user, 2026-10-06): firmware updates and Pod setup ([§5.8](05-interoperability.md)) offer only the channel matching the Nexus build ([nexus §11](../nexus/11-updates.md)); what a normal installation offers a Pod running dev firmware (and vice versa) is undecided → its own session.
- **Pod identity by image — built 2026-10-08, hardware checks owed** ([§5.8](05-interoperability.md); checklist in `docs/clipboard/pod-identity.md`): on a real Pod, BOOTSEL on a saved Pod, the same board erased, a Pod from another PC in Auris Pod Creator, a 0.6.0 image recognised by name, how long the image check takes, and Forget while connected. Still open: the wording of "in its loader" against "updating", and Auris Pod Creator's labels.
- **Major `state.json` migration** on upgrade: undesigned on purpose until the first major bump; until then every change stays additive → [setup §10](../setup/10-open-items.md).
- **Normal/Dev installation coexistence** on one machine → [setup §10](../setup/10-open-items.md), [service §18.3](../service/18-release-variants.md). Moot during beta, where only the Dev variant is released.
- **Auris's own licence** is not chosen; the repo goes public at v1.0.0 (no `LICENSE` file yet, [nexus §5.8](../nexus/05-screens.md)). Signing then moves to SignPath ([setup §9](../setup/09-code-signing.md)).
- **Control-channel catalog growth** beyond today's set is ongoing work, always through the `tools/protocol-gen/` schema (append-only IDs, enforced) → [service §16.1](../service/16-pod-protocol.md).

## Settled — do not reopen by accident

- **Downgrading a Pod's firmware is unsupported** (user, 2026-10-03): only upgrades are offered, and Auris Service refuses an image that is not try-before-you-buy, which every firmware up to 0.5.0 is not. Releases before 1.0.0 are pre-releases nobody is expected to go back to.
- **PC and Pod releases are not coupled**; compatibility comes from keeping both up to date, not from version negotiation ([§5.6, §5.7](05-interoperability.md)).
