# Smaller open questions (§14)

Likely folded into whichever topic above they end up touching — not worth
their own session on their own.

- ~~Mailbox backpressure/overflow policy~~ — decided 2026-10-01: an AurisPair
  coalesces consecutive queued volume values; every other mailbox stays
  unbounded with its reason recorded (Service §4, "Backpressure")
- ~~Whether a dedicated connection-fault supervisor is needed~~ — closed
  2026-10-01: not needed, structured cleanup covers every exit (Service §10.4)
- ~~Whether `settings.json` needs a `FileSystemWatcher`~~ — closed
  2026-10-01: no; hand edits apply on restart, stop the Service first
  (Service §3.8)
- ~~Pod label when the paired card is absent~~ — decided 2026-10-02: "Card
  unavailable" / "Scheda non disponibile" (`src/Auris.Pod/src/ui/i18n.c`,
  Pod §4 status table)
- ~~Service self-update/deployment story (distinct from Pod firmware update)~~
  — owned by Auris Setup since 2026-09-22 (install/upgrade/repair built,
  `src/Auris.Setup/CLAUDE.md` §4–§11); its one open part is the `state.json`
  migration flow (§10 there)
