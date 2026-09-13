# Core Audio backend

Real audio endpoint control + notifications — currently a no-op placeholder
(`CoreAudioBackend` logs a warning and detects nothing).

See: src/Auris.Service/CLAUDE.md §3.3 (Audio Watcher), §3.5 (AudioLink),
§15.6 (backlog table).

- [ ] Audio Watcher: `IMMNotificationClient` subscription for system-wide
      endpoint add/remove (discovery only, not volume/mute)
- [ ] AudioLink: `IAudioEndpointVolume` get/set + `RegisterControlChangeNotify`
      per-endpoint listener, live only when the pair is fully operational (§6.4)
- [ ] Verify endpoint volume/mute control actually works under the virtual
      service account `NT SERVICE\AurisService` (§10.7) — expected to work
      (endpoint volume is machine-wide) but unverified
