# fw-update-bootsel — spike for option A

Throwaway brick for the Pod firmware-update feasibility work (`docs/clipboard/nexus-firmware-update.md`,
"Feasibility desk check", option A). Delete it once its findings are written into that note.

**Question.** Can firmware put the Pod into the boot ROM's USB loader by itself, with no button, and can the PC
then write a new image into it without a driver install, leaving the settings region (`0xFF0000`) intact?

**What it is.** A 12 KB firmware that does nothing but wait three seconds after power-up and call
`rom_reset_usb_boot` with the mass-storage drive disabled, so only the loader's PICOBOOT interface appears. A real
Pod would do this on a command from Service; a timer is enough to answer the question.

## Build

Same toolchain as the Pod (`src/Auris.Pod/CLAUDE.md` §7): `cmake -G Ninja -S . -B build -DCMAKE_BUILD_TYPE=Release`
then `cmake --build build`, inside the `vcvarsall` environment. Output: `build/fw_update_bootsel.uf2`.
Also have a normal Pod build at hand (`src/Auris.Pod/build-devrel/auris_pod.uf2`) — it is the "new firmware".

## Steps

1. With the normal Pod firmware running, open the settings panel, change **Language** and **Brightness** away
   from their defaults, and close the panel (that is when settings are written, Pod §9.3). Note the values.
2. Hold BOOTSEL, plug the Pod in, and copy `fw_update_bootsel.uf2` onto the RP2350 drive.
3. Wait about five seconds, then run `.\observe.ps1`.
4. Run `picotool info -a` (from `<ProgramFiles>\RaspberryPi\picotool-2.3.1` on the work PC).
5. Run `picotool load -v -x <path to auris_pod.uf2>` — writes, verifies, and starts the new image.
6. Run `.\observe.ps1` again, and look at the Pod.

To get out of the loop at any point: hold BOOTSEL while plugging in, and copy the normal firmware's `.uf2` onto the
drive as usual. The brick touches no flash itself, so it cannot break anything the button cannot undo.

## Pass / fail

| Step | Pass | Records |
|---|---|---|
| 3 | One `VID_2E8A` device, status OK, **no drive letter**, bound to `WinUSB` (or another in-box driver) without any install prompt | Name, PID and service as printed |
| 4 | picotool finds the device and reads its info, **no Zadig or driver install** | The first lines of its output |
| 5 | `load` completes and verify reports OK; the Pod restarts by itself | Time taken |
| 6 | Auris Pod is back (`VID_1209&PID_4155`) and the Language and Brightness from step 1 are kept | Settings as shown |

If step 3 or 4 fails because no driver binds, that is the result, not a setup problem to fix with Zadig: option A
needs the loader to work without a driver install (root `CLAUDE.md` §2).

A second round, once these pass: the same steps 3–6 with a minimal C# PICOBOOT client instead of picotool — the
code Service would actually run. Not written yet, on purpose: it is only worth writing if the driver question above
comes out right.
