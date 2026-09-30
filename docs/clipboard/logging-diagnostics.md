# Logging / diagnostics gaps

See: src/Auris.Service/CLAUDE.md §8 step 2, §11.

**Both items done — this topic can be deleted** (noted 2026-09-30; they were
built 2026-09-14 and recorded in `decided-not-implemented.md`, but never ticked
here).

- [x] Windows Event Log sink for significant low-frequency events — built
      2026-09-14 (`LogFileSinkBinder`, `event-log-verbosity`); only a real
      Windows service writes to it, and only when Auris Setup registered the
      source (§11)
- [x] `STOP_PENDING` checkpoints reported to the SCM during shutdown drain —
      built 2026-09-14 (`ShutdownCheckpoint`, one report per bounded shutdown
      phase). What remains is measuring the `ShutdownPhaseHints` values, which
      are guessed (Service §15.6) — not a logging gap
