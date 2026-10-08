# Debug & Test Sandbox

Isolated mini-projects for testing a single feature during development, especially when the counterpart (firmware, service) is missing or a specific communication has to be debugged in isolation. They are development tools and are not part of the ecosystem's release.

Each mini-project lives in its own subfolder with its own README explaining its purpose.

Projects here:

- `Auris.VirtualPod/` + `Auris.VirtualPod.Client/` — a virtual Pod that speaks the real protocol to Auris Service through the debug bridge (Debug builds of Service only). See the project's README.

Firmware bring-up bricks for the Pod (display, multicore, USB/WinUSB) are not kept here. Each was removed once its findings were written into the Pod chapters (`docs/pod/`). Vendor-derived ones can be recovered from git history.
