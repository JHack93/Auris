Handoff: Nexus fixes found by the 2026-10-10 live test pass
Belongs to: docs/nexus/13-open-items.md (every item below is written there in full)

The 2026-10-10 live test pass recorded these as open items (commits 814cb19..9c23397). A first fix session then closed
items 1, 2 and 7 plus window and trace-window problems found along the way (160faa7, ef536f0, 241dc36, not pushed).
This file only points at what is left and carries what the open items do not: the order, the state of the machine and
how to verify. Make your own plan from the open items; plan before building (multi-file).

## Left, suggested order

3. **Firmware notification keeps Update during an update**: becomes a progress bar matching the Firmware tab's
   (user's design, in the item).
4. **"Waiting — the Pod is not connected" during an update** (`Pairing_Suspended` on Pod Detail while `Updating`,
   `WaitingForLoader`, `InLoader`). Smallest; do it first or with 3.
5. **No offer when a Pod arrives with older firmware** until Search again: user's event-driven design is in the item
   (compare with the cache on arrival, check online only if that says an update exists).
6. **Show the Pod's firmware build type**: where and how is still the user's call. Proposed, not yet answered: a small
   "Developer" tag beside the version in Pod Detail's header and the Firmware tab, nothing for a standard build.

4, 3 and 5 were meant as one firmware-update batch, planned together.

## State of the machine

- Installed: PC 0.10.0-beta.1 **Dev-Release** (built before this session's fixes); Pod 716F4DA814D79F65 on published
  **developer 0.8.0**, paired to the G635 mic.
- Both log levels are at `warning`. The installed Service still reports `information` as the default (so Settings
  shows a reset arrow there); this tree's default is `warning`.
- To get an update offered, put the Pod on a 0.7.9 developer image: set `src/Auris.Pod/src/pod_version.h` to 0.7.9,
  build `build-devrel`, restore the header. Flash by BOOTSEL copy (the user presses BOOT+RESET).

## Verifying Nexus UI on this machine

- **Debug exe**: `src\Auris.Nexus\bin\Debug\net10.0-windows10.0.19041.0\Auris.Nexus.exe`. The sibling
  `bin\Debug\net10.0-windows\` is a stale leftover from an old target framework (it shows an ancient splash); never run it.
- **Start it from a Terminal-panel tab** (`run_in_terminal`), not the agent shell: a GUI started from the agent shell
  dies when that command ends. Arguments: `--devtools-port 9333 --pipe Auris.Service` (no dev Service running, so
  point it at the installed one; without `--pipe` it sits on "Connecting…").
- Stop it with `CloseMainWindow()` on the Debug process (graceful) before rebuilding: it locks the output.
- **CDP**: a scratchpad `.ps1` with `ClientWebSocket` worked (Runtime.evaluate, Input.dispatchMouseEvent,
  Page.captureScreenshot). The main and undocked trace pages are both titled "Auris Nexus"; tell them apart by
  `.dock-panel.floating`. Open the trace terminal with `Blazor.navigateTo('/settings')` and its Open button.
- **Synthetic input is not enough for window-chrome behaviour**: CDP clicks do not press the physical button, so
  `DragMove`/caption-drag and real double-click quirks do not reproduce (the title-bar double-click bug only showed with
  a real mouse, found by recording page events over CDP while the user clicked). Ask the user for those checks.
- Restoring a file with `Copy-Item` keeps its old timestamp and MSBuild skips the rebuild; touch it.

## Reproducing 3, 4, 5

Put the Pod on the 0.7.9 image, then watch Pod Detail and the notification before and during **Update**. Don't drive
Nexus with computer use: it launched a second instance and the running window went blank for that tool.
