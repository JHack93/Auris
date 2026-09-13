# Debug bridge + Virtual Pod

Lets Pod-handling logic be developed/tested before real firmware exists.
Nothing under tools/debug/ exists yet.

See: src/Auris.Service/CLAUDE.md §9, §10.3, §14 (open item on whether it
grows a GUI).

- [ ] Second named pipe, ACL restricted to the service's own user (§10.3)
- [ ] `DebugPipePodDiscovery` / `DebugPipePodTransport` implementing the same
      `IPodTransport` / `IPodDiscoverySource` interfaces as the real backend
- [ ] Compile-time exclusion in Release via `AURIS_DEBUG_BRIDGE` symbol
      (distinct from generic `DEBUG`)
- [ ] `tools/debug/` console tool ("Virtual Pod") speaking the real
      control-channel protocol via generated `Auris.Contracts` types
- [ ] Open question: console-only for now, or grow a GUI (slider/mute mirror)
      for real-time interactive testing? — not decided
