# Nexus-driven Pod firmware update — brainstorm notes

Parked (`src/Auris.Nexus/CLAUDE.md` §11) until Auris Pod firmware exists — this is scratch material for whoever
picks the flow up, not a spec.

Two things are already settled and don't need re-litigating:

- Nexus → Service → Pod only, never Nexus → Pod directly (root CLAUDE.md §5.1 — Nexus never touches USB/hardware,
  full stop, no exception for this).
- Nexus hands Service a file **path**, not a streamed blob over the pipe. Implies a shared staging folder under
  `%ProgramData%\Auris` with the ACL mirrored from `logs\` (`src/Auris.Service/CLAUDE.md` §10.5): write open to
  interactive users, read restricted to the service account — the opposite direction from `state.json`/
  `settings.json`, same idea as `logs\` just flipped which side writes.

Everything else, genuinely open:

- **Pod-side state.** The Pod is presumably unusable while flashing — needs a state distinct from the existing
  §6.2 table (`Flashing`? `Updating`?). Does the paired AudioLink side suspend too, same as any other "Pod not
  live" case? Probably yes, not confirmed.
- **Boot-button question.** If the RP2350 needs physical intervention (its own bootloader entry) to accept new
  firmware, that caps what "flash from Nexus" can mean regardless of how nice the software side is. Needs an
  answer from the firmware/hardware side (see the RP2350 reference material and whatever the firmware branch
  settles on for bring-up) before this can be designed for real.
- **Transfer path once flashing starts.** Root §5.3 reserves the Bulk data channel for exactly this, not yet
  implemented. Service reads the staged file and streams it to the Pod — over that channel, presumably, but the
  actual framing/chunking/ack scheme is undesigned.
- **Command syntax.** Something like `flash-pod --serial S --file <path>` — exact shape, whether it's privileged,
  and how progress is reported back to Nexus (a new event? polling `pair-status`-style, which would violate the
  no-polling default, root §4.1 — probably wants a progress *event* stream instead) are all open.
- **Where the file comes from.** The idea floated: Nexus can check a repo for available firmware, download it, and
  place it in the staging folder itself, then tell Service which file to use for which Pod. That's a Nexus-side
  concern (network access, versioning, trust of the downloaded binary) layered on top of the staging-folder
  mechanism above — needs its own design pass (signature/integrity check on the downloaded firmware before Service
  ever reads it, at minimum).
- **Atomicity/failure handling.** What happens if the Pod disconnects mid-flash, or the file turns out to be
  corrupt/wrong — does the Pod brick, recover to its previous firmware, or need the boot-button path regardless?
  Depends entirely on what the RP2350/TinyUSB bootloader actually supports.
