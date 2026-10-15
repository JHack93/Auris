# 9. Ecosystem Open Items

Cross-cutting items still open, each with where it will be decided. A decided item is removed and its decision written into the owning document. Component open lists: [service §14](../service/14-open-items.md), [pod §8](../pod/08-open-product-decisions.md), [nexus §13](../nexus/13-open-items.md), [setup §10](../setup/10-open-items.md).

## Open

- **First public release, 1.0.0**: going public, the CI build and SignPath signing, and the 1.0 cut-off bumps (protocol, `state.json` major with its first installer migration, string contract). Planned with the user on 2026-10-15; the plan, its decisions and the work list are in [`docs/clipboard/public-release-1.0.md`](../clipboard/public-release-1.0.md) until each lands in its chapter. The licence is settled ([§6](06-repository-structure.md)).

## Settled — do not reopen by accident

- **Downgrading a Pod's firmware is unsupported** (user, 2026-10-03): only upgrades are offered, and Auris Service refuses an image that is not try-before-you-buy, which every firmware up to 0.5.0 is not. Releases before 1.0.0 are pre-releases nobody is expected to go back to.
- **PC and Pod releases are not coupled**; compatibility comes from keeping both up to date, not from version negotiation ([§5.6, §5.7](05-interoperability.md)).
