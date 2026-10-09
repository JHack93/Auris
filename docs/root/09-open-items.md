# 9. Ecosystem Open Items

Cross-cutting items still open, each with where it will be decided. A decided item is removed and its decision written into the owning document. Component open lists: [service §14](../service/14-open-items.md), [pod §8](../pod/08-open-product-decisions.md), [nexus §13](../nexus/13-open-items.md), [setup §10](../setup/10-open-items.md).

## Open

- **Next release ships protocol 4 on both sides** ([§5.7](05-interoperability.md), 2026-10-09): the PC software and Pod firmware 0.8.0 go out together (`src/Auris.Pod/src/pod_version.h` still says 0.7.0); a PC release alone shows every Pod as incompatible. Delete this item once both are published.
- **Major `state.json` migration** on upgrade: undesigned on purpose until the first major bump; until then every change stays additive → [setup §10](../setup/10-open-items.md).
- **Auris's own licence** is not chosen; the repo goes public at v1.0.0 (no `LICENSE` file yet, [nexus §5.8](../nexus/05-screens.md)). Signing then moves to SignPath ([setup §9](../setup/09-code-signing.md)).
- **Control-channel catalog growth** beyond today's set is ongoing work, always through the `tools/protocol-gen/` schema (append-only IDs, enforced) → [service §16.1](../service/16-pod-protocol.md).

## Settled — do not reopen by accident

- **Downgrading a Pod's firmware is unsupported** (user, 2026-10-03): only upgrades are offered, and Auris Service refuses an image that is not try-before-you-buy, which every firmware up to 0.5.0 is not. Releases before 1.0.0 are pre-releases nobody is expected to go back to.
- **PC and Pod releases are not coupled**; compatibility comes from keeping both up to date, not from version negotiation ([§5.6, §5.7](05-interoperability.md)).
