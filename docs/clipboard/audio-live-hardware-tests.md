# Audio live-hardware tests

Postponed by the user (2026-09-14) — "keep the unplugging tests for another
moment". Not a design question: the logic is covered by automated tests over
the native seam (`FakeCoreAudioSystem`, flow tests); what is missing is watching
the real Windows callbacks drive it.

See: src/Auris.Service/CLAUDE.md §3.3, §15.2 (Core Audio backend, endpoint
failure), §17 (identity tiers); docs/clipboard/core-audio-backend.md.

Setup: run the service with a scratch data directory and follow its log
(`resolved to known audio … by <Tier>`, `changed:`, `no longer present`), with
`list-audio` over the pipe. A Virtual Pod paired to an endpoint shows the
`StateSync`/`AudioName` side.

Checklist:
- [ ] Unplug/replug the G635 while paired: departure →
      `paired-audio-unavailable` → resume by `HardwareSerial`, AudioName resent.
- [ ] Disable/enable an endpoint in Sound settings (state change path).
- [ ] Rename an endpoint in Sound settings while running: re-report with the
      new `endpoint-name`, same audio ID, `AudioName` resent to a paired Pod.
- [ ] Move a serial-less USB device to another port: expected `Model` tier
      (or `ContainerId`), pairing kept.
- [ ] Driver update/reinstall on the Realtek card: expected
      `LocationByFormFactor` if slots were renumbered.
- [ ] Endpoint volume/mute under `NT SERVICE\AurisService` (§10.7) — needs the
      install story first.
