# Changelog — Auris Pod firmware

What changed in each release of the Auris Pod firmware. It is versioned on its own, separately from the Auris PC
software, which has its own changelog: [CHANGELOG.md](../../CHANGELOG.md).

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/). Each version names the GitHub release that ships it. Up to 1.0.0 every
release was a beta (a GitHub pre-release); from 1.0.0 releases are final, and "beta" marks an occasional pre-release
of untested or unfinished work. From 0.7.0 to 1.0.0-beta.1 each release carried both variants: the file marked "dev" is the Dev-Release, which also
includes developer tools; up to 0.6.0 only the Dev-Release was published. From the release after 0.4.0 on, a
version may also list **Known issues**: bugs found in it and not fixed yet — not features still to come.

To install a release, hold the BOOTSEL button while plugging the Pod in, then copy the `.uf2` file onto the drive
that appears.

## [Unreleased]

## [1.1.0] — 2026-12-05 · release `pod-v1.1.0`

### Added
- Touch lock, against accidental touches: the volume and the mute change only after a press held still for a set
  time, so a hand or a headphone cable brushing the screen changes nothing. Each control has its own time, from
  200 ms to 1.5 s, or Off. Tap the new lock button in the settings panel to turn the lock on or off, and hold it to
  set the times. While it is on, a lock icon shows beside the link icon, the volume ring thickens when it is ready to
  drag, and a ring fills around the mute button while you hold it.

### Changed
- Releases no longer include the Dev-Release firmware (the file marked `dev`); Auris Nexus offers Pods on it no
  further updates. Install the normal firmware to keep updating.

## [1.0.0] — 2026-10-17 · release `pod-v1.0.0`

### Added
- The firmware is now free software under the GNU General Public License v3.0 or later. Each release also carries
  `THIRD-PARTY-NOTICES.md`, the licences of the components built into it.

### Changed
- Firmware 1.0 needs Auris for Windows 1.0 or later; with an older version the Pod asks to update the PC software.

## [0.14.1] — 2026-10-15 · release `pod-v0.14.1-beta.1`

### Added
- Dev-Release only: a temporary **Gesture** page in Dev Tools counts what happened to each touch on the arc and the
  mute button, to track down a rare touch that never reaches the PC.
- Dev-Release only: after the Pod restarts because it froze, the **System** page in Dev Tools shows where it was
  stuck.

### Fixed
- During a fast burst of touches, a volume drag could reach the PC with its start but not its end; every drag the
  Pod accepts now arrives whole.

## [0.14.0] — 2026-10-15 · release `pod-v0.14.0-beta.1`

### Changed
- When the Pod shows **No service** although Auris is still running, it reconnects by itself as soon as Auris answers
  again; tapping the screen asks again. Needs Auris 0.14.0-beta.1 or later: with an older one the Pod shows that the
  PC software needs an update.

## [0.13.0] — 2026-10-14 · release `pod-v0.13.0-beta.1`

### Changed
- Scrolling and sliding pages draw slightly faster.
- While you drag the volume, the mute icon follows a mute made elsewhere (in Windows, or by another app) at once,
  instead of after you let go. A volume change made elsewhere while you tap mute shows at once too. Needs Auris
  0.13.0-beta.1; with an older one the Pod behaves as before.

## [0.12.0] — 2026-10-13 · release `pod-v0.12.0-beta.1`

### Added
- The Pod can receive timing and touch calibration from Auris (developer releases only send it). It takes a
  moment, during which touches are ignored; if it takes longer, the screen shows "Configuring…" and then goes
  back to normal on its own. This firmware needs the matching Auris Service: an older one shows it as "Update Auris Nexus".

### Changed
- The spinning circle shown while the Pod waits is thinner. "Not responding" now shows an icon instead of it: it
  is not something that ends by waiting, and a tap asks again. Status icons sit a little lower, closer to the
  centre of the screen.
- When the Pod and Auris are on incompatible versions, the Pod now says which one to update: "Update firmware"
  when the Pod is behind, "Update Auris Nexus" when the PC software is. Before, it always asked for a firmware
  update.
- While the Pod connects to Auris, it shows "Connecting…" with a spinner instead of briefly showing "Not paired".
- While the PC sleeps, or the Pod is disabled in Device Manager, the Pod now switches its screen and touch off and
  slows itself down to draw as little power as it can, instead of showing "No service". Touching it does nothing
  and does not wake the PC. When the PC wakes, the Pod lights up again on its own, ready to use.

## [0.11.0] — 2026-10-11 · release `pod-v0.11.0-beta.1`

### Changed
- Developer firmware only: the render benchmark now plays what a user does — volume, mute, the settings panel, its
  pages, rotation and the developer pages — through the real touch path, and shows its results on pages you swipe
  through.

## [0.10.0] — 2026-10-11 · release `pod-v0.10.0-beta.1`

### Added
- Developer firmware only: a draw-time page showing where each frame's drawing time goes, split into slow,
  medium and fast frames.

### Changed
- In the settings panel, the name at the bottom now stays in place while the buttons scroll, and buttons scrolled
  toward it fade out instead of passing behind it.
- Developer firmware only: the developer tools are now a Dev Tools menu behind the DEV button, with separate
  pages for the link, input, drawing and system figures, the render benchmark, and Start/Stop, Freeze and Reset
  for all of them.
- Scrolling and sliding the settings pages are about twice as fast: page backgrounds and their round edges are
  cheaper to draw, the Pod draws in fewer, taller strips, and the work of sending each frame to the screen —
  including turning it when the Pod is rotated — now runs on the Pod's second processor core.

## [0.9.0] — 2026-10-11 · release `pod-v0.9.0-beta.1`

### Added
- Developer firmware only: a developer tools page in the settings panel (the DEV button) showing the Pod's
  connection, message and touch counters, frame times, and chip readings such as clocks, memory, temperature and
  USB events, with controls to pause, reset and freeze them.

### Changed
- Dragging and scrolling are smoother: the Pod no longer pauses its drawing to read the touch panel, which took
  about a tenth of every frame while a finger was down.

## [0.8.0] — 2026-10-09 · release `pod-v0.8.0-beta.1`

### Added
- The Pod tells Auris whether it runs developer or standard firmware, so updates keep the kind it has. Needs the Auris
  PC software released with it; an older version shows this Pod as needing a firmware update.

### Changed
- Standard firmware ignores the developer tools' simulated touches, which only the developer firmware acts on.

## [0.7.0] — 2026-10-08 · release `pod-v0.7.0-beta.1`

### Added
- The firmware carries the Pod's identity, so Auris recognises a board holding it as an Auris Pod even while it
  waits in update mode, with Auris 0.9.0-beta.1 or later.

### Changed
- The Pod runs faster: its processor now runs at 220 MHz instead of 150, so animations and screen changes are
  smoother.

## [0.6.0] — 2026-10-03 · release `pod-v0.6.0-dev-beta.1`

### Added
- The Pod can be updated from the PC with Auris 0.6.0-beta.1 or later, with no button to press. If a new firmware
  does not start properly, the Pod goes back to the one it had by itself. Installing this version on a Pod with older
  firmware asks you once to press BOOT + RESET on it, from Auris Nexus.
- While it is being updated, the Pod shows "Updating Firmware… Don't Unplug".

### Changed
- The message under the status icon ("No service", "Not paired"…) sits closer to the icon.
- Needs the Auris PC software released with it. An older version shows this Pod as needing a firmware update.

## [0.5.0] — 2026-10-02 · release `pod-v0.5.0-dev-beta.1`

### Changed
- While the PC is asleep, or the Pod is disabled in Windows' Device Manager, the Pod shows "No service" instead of
  its controls. They come back by themselves when the PC wakes or the Pod is enabled again.

### Fixed
- After a long time untouched, the first tap no longer does nothing.
- A Pod disabled in Windows' Device Manager no longer keeps showing its controls until it is touched.

## [0.4.0] — 2026-09-28 · release `pod-v0.4.0-dev-beta.1`

### Changed
- Settings lists scroll smoothly and keep gliding after you let go, fit the round screen, and show where you are with
  a small arc along the edge.

## [0.3.0] — 2026-09-28 · release `pod-v0.3.0-dev-beta.1`

### Changed
- The screen draws faster and more smoothly, also when the display is rotated.
- Opening a settings page no longer shows the panel behind it while it slides.

### Added
- Developer builds show more about the Pod's hardware in Info: chip temperature, clocks and memory.

## [0.2.0] — 2026-09-25 · release `pod-v0.2.0-beta.1`

**Needs Auris 0.2.0 or later.** With an older Auris, the Pod shows that an update is needed.

### Added
- A **settings panel** on the Pod itself: screen brightness, dimming when idle, rotation, language (English or
  Italian), and an Info page with the firmware version and serial number.
- The Pod shows its own name, as set in Auris Nexus.

### Fixed
- A quick tap after the Pod has been idle for a few seconds is no longer lost.
- No more brief "not responding" warning with sound cards that are slow to report a change.

## [0.1.0] — 2026-09-25 · release `pod-v0.1.0-beta.1`

The first firmware beta.

### Added
- Tap the centre to mute or unmute, drag around the ring to set the volume.
- Shows the name of the sound card it controls, with a microphone or speaker icon.
- Tells you what's wrong when it can't work: Auris not running, not paired, no audio device, or a firmware update
  needed.
- Works as soon as it's plugged in: no driver to install.

[Unreleased]: https://github.com/JHack93/Auris/compare/pod-v1.1.0...HEAD
[1.1.0]: https://github.com/JHack93/Auris/releases/tag/pod-v1.1.0
[1.0.0]: https://github.com/JHack93/Auris/releases/tag/pod-v1.0.0
[0.14.1]: https://github.com/JHack93/Auris/releases/tag/pod-v0.14.1-beta.1
[0.14.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.14.0-beta.1
[0.13.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.13.0-beta.1
[0.12.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.12.0-beta.1
[0.11.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.11.0-beta.1
[0.10.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.10.0-beta.1
[0.9.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.9.0-beta.1
[0.8.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.8.0-beta.1
[0.7.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.7.0-beta.1
[0.6.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.6.0-dev-beta.1
[0.5.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.5.0-dev-beta.1
[0.4.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.4.0-dev-beta.1
[0.3.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.3.0-dev-beta.1
[0.2.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.2.0-beta.1
[0.1.0]: https://github.com/JHack93/Auris/releases/tag/pod-v0.1.0-beta.1
