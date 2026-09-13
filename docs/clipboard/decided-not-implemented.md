# Decided, not yet coded

Pure implementation work — no design discussion needed, decisions are already
recorded in src/Auris.Service/CLAUDE.md. Full detail: §15.6 backlog table.

- [ ] Remove `Auris:Pairing:ExclusiveEndpoints` option — exclusivity must be
      an unconditional rule in the Association Arbiter (§3.1)
- [ ] Output mode: per-command `--output` override, `--output` as a reserved
      global option, JSON envelope always answered in JSON (§5)
- [ ] Parser: declared option schema per command, reject unknown options,
      typed validation, `help <verb>` (§5)
- [ ] Settings catalog: add `log-retention-days`, `log-max-file-size-mb`,
      `event-log-verbosity`, `gesture-timeout-ms`,
      `require-active-console-session` with full metadata; `reset-setting`;
      logger rebuild on retention/size change (§3.8.1)
- [ ] Single-instance lock file in `Program.cs`, non-zero exit on conflict
      (today only the weaker pipe `FirstPipeInstance` guard exists) (§7 step 0)
- [ ] Fix service name to `AurisService` (currently `"Auris Service"`) (§12)
- [ ] Install story: virtual service account registration, `%ProgramData%\Auris`
      ACLs, Event Log source (§10.7)
