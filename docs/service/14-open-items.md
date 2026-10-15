# 14. Open Items

Only what is still open. A decided item is removed and its decision written into the owning section; decided-but-unbuilt work is [§15.6](15-implementation.md).

## Known test flake

- `BulkTransferFlowTests` (debug-bridge Bulk transfer): a test intermittently times out waiting for the first TunablesSet packet — 4 of 20 full-suite runs, 1 of 30 class-only runs (2026-10-15). Cause not found; `HasDataChannel` is read at `Handshake` (`PodLink`), after the client wrote its data preamble, so a plain attach race is not proven.
