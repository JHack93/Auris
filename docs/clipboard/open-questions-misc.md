# Smaller open questions (§14)

Likely folded into whichever topic above they end up touching — not worth
their own session on their own.

- Mailbox backpressure/overflow policy (considered AurisPair-internal, §4)
- Whether a dedicated connection-fault supervisor is needed beyond
  `try`/`finally` cleanup (§10.4)
- Whether `settings.json` needs a `FileSystemWatcher` for out-of-band manual
  edits, on top of the already-decided in-process notification (§3.8)
- ~~Service self-update/deployment story (distinct from Pod firmware update)~~
  — owned by Auris Setup since 2026-09-22 (install/upgrade/repair built,
  `src/Auris.Setup/CLAUDE.md` §4–§11); its one open part is the `state.json`
  migration flow (§10 there)
