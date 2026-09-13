# Logging / diagnostics gaps

See: src/Auris.Service/CLAUDE.md §8 step 2, §11.

- [ ] Windows Event Log sink for significant low-frequency events (connection
      rejected, elevation denied, start/stop, Pod → incompatible/warning) —
      only console + rolling file exist today
- [ ] `STOP_PENDING` checkpoints reported to the SCM during shutdown drain —
      currently just relies on `HostOptions.ShutdownTimeout` (15s) with no
      incremental reporting
