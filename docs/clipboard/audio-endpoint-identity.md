# Stable audio-endpoint identity

What key(s) Auris Service uses to recognize "this is the same audio device
I already know" across disconnect/reconnect, driver reinstalls, and device
changes — currently unresolved, tracked as an open item since root CLAUDE.md
was written.

See: root CLAUDE.md §9 (open item, assigned here); src/Auris.Service/CLAUDE.md
§3.1 (Device Registry keys `Audios` by endpoint ID today — provisional),
§3.7 (Persistence Manager, `PersistedAudio`: endpoint ID, friendly name, flow,
name), §6.1 (Persistence Trigger Rule — an Audio entity with a custom name
must survive disconnection), §16.4 (`AudioName` — now also re-sent on rename,
implemented 2026-09-13, which only sharpens the point below).

Surfaced concretely during protocol-design brainstorming (docs/clipboard/protocol-design.md
#2): the Pod-visible `AudioName` alias is only as durable as this identity
actually is — if Windows doesn't hand back the same identifier after an
unplug/replug, the alias appears to reset even though persistence itself
is working correctly.

Open questions to bring to the user, with pros/cons, when this starts:
- [ ] What Core Audio identifies as stable across simple unplug/replug of the
      *same* physical device vs. what changes on driver reinstall or a
      different USB port/hub
- [ ] Whether the current `Audios` dictionary key (endpoint ID string) is the
      right persisted identity key, or whether something else (hardware ID,
      container ID, a Service-generated stable alias independent of Windows)
      is more durable
- [ ] What happens on a genuine identity change while paired: is it silently
      treated as a new device (losing the alias/association), or is there a
      reconciliation heuristic (e.g. matching by name + flow when the old ID
      vanishes and a plausible new one appears)
- [ ] Whether this interacts with the audio-groups future feature
      (src/Auris.Service/CLAUDE.md §3.13), which already assumes a stable
      per-member identity inside a group
