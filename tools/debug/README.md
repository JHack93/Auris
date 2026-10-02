# Debug & Test Sandbox

Isolated mini-projects for testing a single feature during development, especially when the counterpart (firmware, service) is missing or a specific communication has to be debugged in isolation. They are development tools and are not part of the ecosystem's release.

Each mini-project lives in its own subfolder with its own README explaining its purpose.

Projects here:

- `Auris.VirtualPod/` + `Auris.VirtualPod.Client/` — a virtual Pod that speaks the real protocol to Auris Service through the debug bridge (Debug builds of Service only). See the project's README.
- `Auris.WindowSpike/` — a throwaway spike that compared window hosts for Nexus (Photino vs WPF). Its decision is taken and written up (`docs/clipboard/nexus-window-spike-results.md`), so the project can be deleted. See its README.

- `fw-update-bootsel/` — a Pod firmware brick for the firmware-update feasibility spike, option A (`docs/clipboard/nexus-firmware-update.md`). Branch `spike/pod-firmware-update` only; deleted once its findings are written up. See its README.
- `fw-update-tbyb/` — the same spike's step 2, options B/C: A/B slots with try-before-you-buy, written by `fw-update-bootsel/PicobootClient`. Same branch and lifetime. See its README.

Firmware bring-up bricks for the Pod (display, multicore, USB/WinUSB) are not kept here. Each was removed once its findings were written into `docs/clipboard/` and `src/Auris.Pod/CLAUDE.md`. Vendor-derived ones can be recovered from git history.
