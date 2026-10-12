// The Pod's adopted tunables table, and the TunablesSet / TunablesEcho payloads
// (docs/root/05-interoperability.md §5.3, docs/pod/09-runtime-tunables.md §9.2). Core 0 only.
//
// One value per tunable in the contract's catalog (auris_protocol.h, AURIS_TUNABLES), starting on its
// default. A TunablesSet names the overrides; every tunable it leaves out goes back to its default,
// so each set is complete on its own and an empty one means "all defaults". Values are clamped to
// the contract's range, never refused, and the echo reports what was adopted.
//
// Adoption is all or nothing: a malformed set, a duplicate key or a bad CRC leaves the table as it
// was. An unknown key or a key sent with the wrong type is skipped and reported, and the rest of the
// set is adopted — under the exact protocol match neither can happen, so these are defensive.
#pragma once

#include <stdint.h>

#include "auris_protocol.h"

// Adopts every default and pushes them out to both owners (tunables.h, ui/input_tunables.h). Once,
// at boot.
void tunable_set_init(void);

// Parses and, if valid, adopts a TunablesSet payload. Returns an AURIS_BULK_STATUS_*.
uint8_t tunable_set_apply(const uint8_t *payload, uint32_t len);

// Writes the TunablesEcho payload for the last apply — the whole adopted table and the entries that
// apply skipped — into `out` (AURIS_TUNABLES_ECHO_MAX_LENGTH bytes). Returns its length.
uint32_t tunable_set_write_echo(uint8_t *out);
