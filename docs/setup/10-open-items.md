# 10. Open Items

- **Major `state.json` migrations on upgrade** ([service §3.7](../service/03-macro-architecture.md), [§15.6](../service/15-implementation.md)). **Deferred on purpose (user, 2026-10-02)**: designed and built together with the first major schema bump, since there is nothing to migrate or test it against (`state.json` is at 2.2, every step since 2.0 additive). Until then **every change to `state.json` must stay additive** (a minor bump); a change that cannot is the trigger to design this first.
- **Normal (non-Dev) installer variant and normal/Dev coexistence** — after beta ([service §18.3](../service/18-release-variants.md)).
- **Full install on a machine without the .NET Desktop Runtime** — still to verify ([§6](06-prerequisites.md)).
- **Live checks of `/QUICK` updates on a published release** — owed on the next release ([nexus §13](../nexus/13-open-items.md)).
