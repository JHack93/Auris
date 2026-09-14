# Decided, not yet coded

Pure implementation work — no design discussion needed, decisions are already
recorded in src/Auris.Service/CLAUDE.md. Full detail: §15.6 backlog table.

- [x] Remove `Auris:Pairing:ExclusiveEndpoints` option — exclusivity must be
      an unconditional rule in the Association Arbiter (§3.1) — done
      2026-09-14: `AssociationArbiter` no longer takes `IOptions<AurisOptions>`,
      always rejects a second Pod claiming an already-paired endpoint; option
      removed from `AurisOptions`/`appsettings.json`. Full suite (228 tests)
      still green — existing exclusivity tests already exercised the
      always-on behavior.
- [x] Output mode: per-command `--output` override, `--output` as a reserved
      global option, JSON envelope always answered in JSON (§5) — done
      2026-09-14: `UiPipeSession` strips `--output` before routing (never seen
      by `mode`, which keeps its own use of the same flag name) and applies it
      to that one response only; a JSON-enveloped request now always gets a
      JSON reply regardless of connection mode (previously a real bug — text
      mode + envelope got a text reply, with no `id` to correlate).
- [x] Parser: declared option schema per command, reject unknown options,
      typed validation, `help <verb>` (§5) — done 2026-09-14:
      `CommandOptionDefinition`/`CommandOptionValidator` (String/Number/Choice,
      required flag, min/max, choices); `CommandRouter` validates every command
      against its definition before the handler runs and throws at startup if
      any command declares the reserved `output` option; `help [--verb <verb>]`
      returns one command's full declaration (implemented as `--verb`, not a
      bare positional, to stay consistent with the rest of the grammar — the
      doc's `help <verb>` phrasing was informal, not a literal syntax spec).
      `SetVolume`/`SetMute` handlers simplified now that range/choice
      validation happens once, generically, before they run.
- [ ] Settings catalog: add `log-retention-days`, `log-max-file-size-mb`,
      `event-log-verbosity`, `change-timeout-ms`,
      `require-active-console-session` with full metadata; `reset-setting`;
      logger rebuild on retention/size change (§3.8.1)
- [x] Single-instance lock file in `Program.cs`, non-zero exit on conflict
      (§7 step 0) — done 2026-09-14: `SingleInstanceGuard` exclusively locks
      `<dataDirectory>\.lock` before the host is built; non-zero exit + a
      precise message on conflict; the pipe `FirstPipeInstance` check remains
      as the secondary guard, its message corrected too (no longer guesses).
      Verified with unit tests (`SingleInstanceGuardTests`) and a manual
      two-process smoke test (same directory → primary guard rejects before
      the host builds; same pipe name/different directory → secondary guard
      rejects as designed).
- [x] Fix service name to `AurisService` (§12) — done 2026-09-14, `Program.cs`
- [ ] Install story: virtual service account registration, `%ProgramData%\Auris`
      ACLs, Event Log source (§10.7)
