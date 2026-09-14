# Stable audio-endpoint identity

Resolved and implemented — see `src/Auris.Service/CLAUDE.md` §17 for the design
and §15.2 for implementation notes.

History, briefly:
- 2026-09-13: a Service-generated GUID matched on rediscovery through a
  three-tier cascade (hardware serial → Container ID → FriendlyName, each +
  Flow), ambiguity never guessed (user's rule).
- 2026-09-13/14, while implementing: the user required recognizing every
  endpoint the OS distinguishes — sibling endpoints of one device (opposite
  flows, or several of the same flow), two same-name devices at once — across
  renames, with replacement units allowed. Checked on real hardware: Windows'
  own sibling discriminator is the endpoint's slot (kernel-streaming filter
  reference string + pin, readable via Device Topology), and a rename in Sound
  settings only changes `PKEY_Device_DeviceDesc` (the left half of the composed
  friendly name; the adapter half is a separate property). The cascade was
  rebuilt on non-editable facts only — slot in every key; tiers serial,
  container, location, model (replacement), adapter name, then a form-factor
  fallback for driver changes — resolved globally after every arrival and
  departure. Combination chosen by Claude on the user's delegation.

Still open: nothing design-level. Reconciliation UX for ambiguous matches waits
for Nexus (§17.5).
