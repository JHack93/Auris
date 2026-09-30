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
- [x] Settings catalog: add `log-retention-days`, `log-max-file-size-mb`,
      `event-log-verbosity`, `change-timeout-ms`,
      `require-active-console-session` with full metadata; `reset-setting`;
      logger rebuild on retention/size change (§3.8.1) — done 2026-09-14, built
      out further than originally scoped after discussing Nexus's future needs
      (nothing about that discussion is left open at the Service layer, so
      it's recorded here rather than in its own clipboard note):
      - `SettingInfo`/`SettingDefinition` gained `Category` (`SettingCategory`:
        Logging/Protocol/Security, shared enum in `Auris.Contracts` — root
        CLAUDE.md §5.2), `Owner` (`SettingOwner`: Service/Nexus, same shared
        location), `Default` (always `Read(new ServiceSettings())`, one source
        of truth), `Type` (string/number/choice) and `Min`/`Max`.
      - All five missing settings added to `ServiceSettings`/`Definitions`
        with full metadata; `reset-setting --key K` implemented, reapplying
        the default through the normal validated path.
      - `change-timeout-ms` and `require-active-console-session` actually
        moved off deployment configuration to live runtime settings:
        `AurisPair` now takes a `Func<TimeSpan>` (reads `ISettingsManager`
        live, applies to the next re-armed bracket, not just at pair
        construction) and `ActiveConsoleSessionAuthorizer` reads
        `ISettingsManager.Current` per connection instead of `IOptions`.
        `AurisOptions.PairingOptions`/`PipeOptions.RequireActiveConsoleSession`
        removed along with their `appsettings.json` entries.
      - `LogFileSinkBinder` (new): rebuilds the whole Serilog pipeline and
        swaps it into `Serilog.Log.Logger` when retention/size change — the
        file sink can't change those live on its own. `Program.cs`'s initial
        pipeline now goes through the same `BuildLogger` the binder uses, no
        duplicated pipeline description.
      - Verified: 220 automated tests (new: metadata/range/reset coverage,
        a live change-timeout-ms echo-suppression test with `FakeTimeProvider`)
        plus a manual smoke test against the real service exercising every
        setting over the real pipe and confirming the log-sink rebuild
        actually happens (log lines, files on disk, no exceptions) — the one
        path nothing automated reaches, since `LogFileSinkBinder` isn't part
        of the test host's composition (Serilog isn't wired there at all).
      - Root CLAUDE.md §5.2 gained the cross-cutting `SettingInfo`/
        `Category`/`Owner` note and §9 a new deferred item for Nexus's own
        (never pipe-routed) local settings/logs storage.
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
- [x] Windows Event Log sink (§11) — done 2026-09-14: `LogFileSinkBinder`
      conditionally adds a Serilog `EventLog` sink (`manageEventSource: false`
      — Service never creates/registers the source itself, only Auris Setup
      does, at install time). Registration is checked via a direct registry
      read (`HKLM\...\EventLog\Application\AurisService`), not
      `EventLog.SourceExists` — that API enumerates every log on the machine
      and throws `SecurityException` under a non-elevated account if any one
      of them (Security) isn't readable, confirmed by a real-exe smoke run
      under the interactive dev account. Missing source → one informational
      line to the file sink, sink skipped, no startup failure. Rebuilds live
      on `event-log-verbosity` change, same mechanism as retention/max-size.
      `event-log-verbosity` setting description and §11/§15.6/§3.8.1 updated
      to drop "not built yet." 220 Service tests green (one flow test,
      `PodReconnect_ResumesPairWithFreshSync`, is flaky under full-suite
      parallel execution — reproduced failing/passing with no code change in
      between, unrelated to this work, not investigated further here).
      **Explained and fixed 2026-09-21**: the test read `mic.SubscriberCount`
      the instant the `pod-changed(disconnected)` event landed, but the pair
      deactivates its AudioLink on its own mailbox loop, which is not the
      thread that announced the departure — a bug in the test, never in the
      product. `SimulatedAudioEndpoint.WaitForSubscriberCountAsync` now waits
      for the subscription itself. It became reliably reproducible once a new
      test class shifted the parallel schedule, which is what made it
      findable.
- [x] Auris Setup (root §3/§6): installs Service+Nexus, virtual service
      account registration, `%ProgramData%\Auris` ACLs, Event Log source —
      **built 2026-09-22** (`src/Auris.Setup/CLAUDE.md`) and verified through
      install, upgrade, repair and uninstall. Still undesigned there: migrating
      persisted files on a future major `state.json` change (§3.7,
      `src/Auris.Setup/CLAUDE.md` §10). With that owned by Setup, **nothing in
      this topic is left for Service — it can be deleted** (noted 2026-09-30).
- [x] `STOP_PENDING` SCM checkpoint reporting (§8) — done 2026-09-14:
      `IShutdownCheckpoint` (no-op `NullShutdownCheckpoint` by default in the
      composition root; `AurisServiceLifetime`, a thin subclass of the
      framework's own `WindowsServiceLifetime`, forwards to
      `ServiceBase.RequestAdditionalTime` only when actually running as a
      real Windows Service). Clarified two distinct budgets in the process:
      `HostOptions.ShutdownTimeout` is a single flat .NET-only cap the
      Generic Host applies internally, while the SCM's own
      `dwCheckPoint`/`dwWaitHint` protocol is a rolling window — each report
      renews the SCM's countdown from that moment, so `Orchestrator`,
      `PodWatcher`, `AudioWatcher` and `PipeListener` each report at the
      start of their own bounded shutdown phase rather than one number
      covering the whole sequence. Every `ShutdownPhaseHints` constant is
      **guessed from the code's own internal bounds, not measured** — no
      real Pod or installed service exists yet to test against; §15.6 tracks
      revisiting them once Auris Pod hardware and Auris Setup both exist.
      220 Service + 31 VirtualPod tests green; a real-exe smoke run confirms
      the no-op path (dev console mode) never throws.
