# Changelog — Auris for Windows

What changed in each release of the Auris PC software: **Auris Service**, **Auris Nexus** and **Auris Setup**, which
always ship together under one version. The Auris Pod firmware has its own versions and its own changelog:
[src/Auris.Pod/CHANGELOG.md](src/Auris.Pod/CHANGELOG.md).

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/). Up to 0.8.0 every beta was a Dev-Release only; from 0.9.0 to 1.0.0-beta.1 each came in
a normal variant and a Dev-Release one, which also includes developer tools.
From 0.3.0-beta.1 on, a version may also list **Known issues**: bugs found in it and not fixed yet — not features
still to come.

## [Unreleased]

<a id="v1.0.1"></a>

## [1.0.1] — 2026-12-26

### Changed
- Updates and Pod firmware are downloaded from GitHub without signing in. Auris Nexus and the light installer no longer
  ask for a GitHub sign-in or a token, and no longer use the login of the `gh` command-line tool.

### Fixed
- The light installer no longer installs Auris Nexus in English only when getting the list of languages failed and
  GitHub answers again before the installation goes on.

### Security
- Auris Nexus ships updated Microsoft web components, which fixes a high-severity vulnerability in one of them
  ([GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53)).

<a id="v1.0.0"></a>

## [1.0.0] — 2026-12-05

The first final release: from now on releases are final, and a beta is published only for a build that carries
untested or unfinished work.

### Changed
- Auris Nexus finds the Auris Pod firmware's final releases, which no longer carry "beta" in their name.
- Releases no longer include the Dev-Release variant (the files marked `-dev`). A Dev-Release installation stops
  receiving updates; install the normal release to keep updating.
- Auris Nexus's Info page reads "© 2026 Giuseppe Gasparro", without "and contributors": the project takes no
  contributions.

<a id="v1.0.0-beta.1"></a>

## [1.0.0-beta.1] — 2026-10-17

### Added
- Auris is now free software under the GNU General Public License v3.0 or later; Auris Nexus's Info page names the
  licence.
- When Auris Nexus runs over Remote Desktop (or a Hyper-V Enhanced Session), it now explains that Auris only accepts
  the user signed in at the PC's console, instead of just saying it couldn't connect to Auris Service.

### Changed
- Auris 1.0 no longer works with Auris Pods running 0.x firmware: Auris Nexus shows them as needing an update and
  offers it.
- Upgrading from a 0.x beta keeps your Pods' names, pairings and audio devices: Auris Setup updates the saved data to
  the new format and keeps a copy of the old file beside it.

### Fixed
- In Auris Pod Creator, a long list of boards or firmware versions no longer pushes the dialog past the edge of the
  window; the list now scrolls inside it, and the latest firmware stays in view above the older versions.

<a id="v0.14.2-beta.1"></a>

## [0.14.2-beta.1] — 2026-10-15

### Fixed
- In Auris Nexus, the **Developer** tag after a firmware version was sometimes drawn in the version's typewriter font;
  it now always uses the app's own font.

<a id="v0.14.1-beta.1"></a>

## [0.14.1-beta.1] — 2026-10-15

### Fixed
- Dev-Release only: a Virtual Pod could connect before its data channel was ready and miss its settings transfer;
  it now waits for that channel.

<a id="v0.14.0-beta.1"></a>

## [0.14.0-beta.1] — 2026-10-15

### Changed
- A Pod that shows **No service** while Auris is running reconnects by itself as soon as Auris answers again, or
  when you tap it; **Reconnect** in Auris Nexus is only needed as a last resort. Needs Auris Pod firmware 0.14.0 or
  later: a Pod with older firmware shows as needing a firmware update.

<a id="v0.13.1-beta.1"></a>

## [0.13.1-beta.1] — 2026-10-14

### Fixed
- Auris Nexus: **Sign in** to GitHub (for updates and Pod firmware) showed nothing after the click: the code to enter
  on GitHub and the button to open it now appear at once. After choosing **Use a token**, **Cancel** goes back to
  the choice.

<a id="v0.13.0-beta.1"></a>

## [0.13.0-beta.1] — 2026-10-14

### Changed
- While you drag the volume on the Pod, a mute made elsewhere (in Windows, another app or Auris Nexus) reaches the
  Pod at once instead of after you let go; while you tap mute, a volume change made elsewhere does too. The Pod shows
  it with firmware 0.13.0.

### Fixed
- Auris Nexus keeps the right size and stays sharp when its window moves to a display with different scaling. Before,
  the content came out too large or small and blurred until Nexus was restarted on that display.
- Auris Nexus: the text in notes and warnings (such as "Waiting — the Pod isn't connected") is centred in its
  outline instead of sitting low.

<a id="v0.12.0-beta.1"></a>

## [0.12.0-beta.1] — 2026-10-13

### Added
- Developer releases: a Pod's tunables now reach the Pod. Saved values are sent when it connects and as soon as
  they are saved, every touch and timing tunable of the firmware can be set, and the Pod's own answer — clamped where
  a value was out of its range — is shown beside what was saved. This needs Pod firmware with the same protocol: an
  older Pod shows as needing an update.

### Fixed
- Auris Setup: installing no longer fails with "setting up Auris Service failed" when Setup is started from a
  PowerShell 7 window.
- Auris Nexus: the Pods page's list of devices that could not be used now updates by itself. A Pod freed by another
  program, or unplugged and plugged back in, no longer stays listed there after it connects.

<a id="v0.11.0-beta.1"></a>

## [0.11.0-beta.1] — 2026-10-10

### Added
- Auris Nexus: a Pod running the developer firmware shows a "Developer" tag beside its firmware version, on the Pod
  page and in the Firmware tab, which also tags the available version when it is a developer build.

### Changed
- Logs now record warnings and errors only by default, so they stay short in normal use. An installation that already
  has a log level keeps it; choose "Information" in Settings → Log for more detail.

### Fixed
- Auris Nexus: a Pod that comes back on older firmware is offered the update as soon as it connects, without
  searching again.
- Auris Nexus: once a firmware update starts, its notification shows the update's progress instead of the Update
  button.
- Auris Nexus: during a firmware update, the Pod page no longer says the Pod is not connected.
- Auris Nexus: changing a log level in Settings no longer shows "Something went wrong" in place of the page.
- Auris Nexus: double-clicking the title bar of a maximised window restores it again, and dragging it restores the
  window and moves it in one go, as in other Windows apps.
- Auris Nexus: a maximised window no longer cuts off the edges of the page; the title bar and the navigation bar keep
  their even spacing.
- Dev-Release only: the trace window, when undocked, maximises and restores with a double-click on its title or its
  own button, can be dragged out of a maximised state, and keeps its controls in view whatever the length of the
  lines. Docked on the right or undocked, its controls now share rows as the width allows instead of stacking.

<a id="v0.10.0-beta.1"></a>

## [0.10.0-beta.1] — 2026-10-09

### Changed
- Firmware updates keep the kind of firmware your Auris Pod runs. With the Dev-Release of Auris, a Pod with developer
  firmware is offered developer firmware and a Pod with standard firmware the standard one. A normal installation
  offers standard firmware only, and says so before updating a Pod that runs developer firmware.
- Dev-Release only: Auris Pod Creator lets you choose between developer and standard firmware, and shows which one a
  device already holds. The Debug tab offers injection only for Pods running developer firmware.
- Needs Auris Pod firmware 0.8.0 or later, released with it. A Pod with older firmware shows as needing a firmware
  update, which Auris Nexus offers.
- The Auris logo stays in the Auris Nexus title bar on every page and takes you back to the Dashboard. On detail
  pages the Back button now sits next to it.

### Fixed
- A firmware update no longer switches a Pod between developer and standard firmware without saying so.
- Auris Nexus: on the Dashboard, an unpaired Pod's preview, which opens pairing, no longer shows its label underlined like a text link.
- Auris Nexus: on the Dashboard, a click on the preview of an Auris Pod in update mode or being updated opens its
  firmware page, whether or not a card is paired; it no longer opens pairing or the Pod's general page.
- Dev-Release only: inspecting a Pod's loader right as a firmware update or a Pod setup starts on it no longer
  risks making that update or setup fail.
- Auris Setup (light installer): while it gets the list of languages from GitHub, it now shows a progress page
  instead of appearing frozen.

<a id="v0.9.0-beta.1"></a>

## [0.9.0-beta.1] — 2026-10-08

### Added
- Every release now comes in two variants: the normal installers, and the Dev-Release ones (files marked "-dev"),
  which add developer tools. Installing one over the other switches the PC to it; Auris Nexus then offers updates
  of the variant installed.
- A UI size setting in Auris Nexus (Settings → General): Small, Medium or Large. It resizes everything at once, not
  just the text, and the window grows when needed to fit.

### Changed
- Auris Pod Creator tells an Auris Pod by the firmware on the device, not by whether this PC has seen it: a Pod set up
  on another PC is listed as an Auris Pod, and a Pod whose memory was erased is listed as a new device, shown by
  default.
- A Pod held in BOOT while plugged in shows on the dashboard and the Pods page only while it still holds Auris
  firmware; an erased one stays disconnected.
- Clearer Pod states: "Update mode" for a Pod waiting in its loader, "Updating…" while firmware is being written, and
  "Waiting for BOOT press…" when the update needs you to press BOOT.
- Auris Pod Creator shows the firmware version of a device that already holds Auris firmware, and its filter now reads
  Show "Pod" devices too.
- Every Pod is remembered from the first time it connects, even if you never pair or rename it. Forget removes it at
  once; a Pod still connected stays listed until you unplug it.

### Fixed
- If Auris Nexus loses its connection to Auris Service during a firmware update or while Auris Pod Creator is working,
  it shows how far along the update is as soon as it reconnects, instead of waiting for the update's next step.

### Known issues
- A firmware update offered for an Auris Pod always matches the PC's Auris build, not the Pod's: a Pod running
  developer firmware, plugged into a PC with a normal Auris installation, is updated to normal firmware, and the
  other way round.
- On the dashboard, an Auris Pod that has no card paired shows its preview labels underlined like a link, and a
  click on that preview opens pairing even when the Pod is in update mode, instead of its firmware page.

<a id="v0.8.0-beta.1"></a>

## [0.8.0-beta.1] — 2026-10-07

### Added
- Auris Pod Creator, opened with Create Pod on the Pods page: turns a device held in BOOT while it is plugged in or
  reset into an Auris Pod — a new device, one running other firmware, or an existing Pod being reinstalled. It erases
  the device, installs the firmware version you choose (the latest by default) and starts it, showing each step as it
  goes. Another Auris Nexus window is told when Auris Pod Creator is already in use.

### Fixed
- A status that takes two lines on a Pod's round preview, such as the update mode one, is centred inside it.
- A failed firmware update says what failed in your language, without a technical error text in English (which could
  include a file path with your user name).
- The same goes for every other error message: settings, renaming, pairing, the GitHub sign-in and discovery
  notifications. The messages shown when Auris Nexus can't start or restart Auris Service are now translated too.
- Screen readers announce switches that are off and tabs that are not selected as such; they were read with no state.
- Icons sit exactly centred in their round buttons and badges, including the Back and notification buttons in the
  title bar and the Reconnect button on a Pod's page.
- A page, or a tab of a Pod or sound card page, opens at its top, not scrolled as far as the page left before it.

### Changed
- A Pod put into update mode (BOOT) no longer raises a firmware notification when it already has the latest firmware.
  Its Firmware tab still offers to reinstall it.
- Bigger icons in round buttons (Rescan, View Pod, View card, Copy code), in the search boxes, and in the Pod badges
  on the Sound Cards list.

### Known issues
- If Nexus loses its connection to Auris Service during a firmware update, the Firmware tab shows that the Pod is
  updating but not how far along it is, until the next step of the update.

<a id="v0.7.2-beta.1"></a>

## [0.7.2-beta.1] — 2026-10-06

### Fixed
- The light installer shows that it is downloading Auris, instead of staying on a page whose Install button looks
  like it is waiting for a click — most noticeable during a one-click update.
- Notifications and the bell take the colour of what they report — red for errors, amber for warnings, blue for
  news such as an available update — instead of showing everything in the red of errors.
- Nexus's startup screen opens in the theme chosen in Settings, instead of following Windows' theme until the main
  window appears.
- A first install of Auris pre-selects the language pack for Windows' display language, so a silent or quick install
  on an Italian Windows is no longer left in English only.

### Known issues
- If Nexus loses its connection to Auris Service during a firmware update, the Firmware tab shows that the Pod is
  updating but not how far along it is, until the next step of the update.

<a id="v0.7.1-beta.1"></a>

## [0.7.1-beta.1] — 2026-10-04

### Fixed
- Updates to the English texts are offered like those of any other language, also on an installation that has never
  had an English language pack.

### Known issues
- If Nexus loses its connection to Auris Service during a firmware update, the Firmware tab shows that the Pod is
  updating but not how far along it is, until the next step of the update.
- Update and other notifications are shown in red, the colour of errors, even when they only bring news.

<a id="v0.7.0-beta.1"></a>

## [0.7.0-beta.1] — 2026-10-04

### Added
- Auris updates itself. Auris Nexus looks for a new version when it starts and tells you when there is one; **Update**
  installs it in one go, keeping your settings, Pods and how Auris is installed, and **Customize** opens the installer
  if you want to change something first. Auris Service and Auris Nexus restart by themselves at the end.
- Language updates without reinstalling: when a newer translation is published for a language you have, Nexus offers
  it on its own.
- Two new settings under General: how often to check for updates (every start, daily, weekly, monthly or never), and
  whether to download an update as soon as it is found or only when you install it. The Info page shows where updates
  stand and has a **Check now** button.
- Checking for Pod firmware follows the same setting. Without an internet connection nothing is held up: Nexus tries
  again once the connection is back.
- Auris can be modified without downloading the installer again: Apps & Features now has a **Modify** button for
  Auris, and the Start menu folder a **Modify Auris** shortcut.
- Setup can start over with a clean install: when saved settings and Pod associations are found, it offers to
  delete them first (off unless you tick it).

- Uninstalling with "delete saved data", and a clean install, now also remove Auris Nexus's settings and logs for
  your account.

### Fixed
- Downloaded Pod firmware no longer stays on disk after an update: Auris Nexus deletes it once the update has
  started, and clears anything an earlier run left behind. Setup also clears what is left there when it upgrades or
  uninstalls Auris.
- Uninstalling with "delete saved data" left Auris Nexus's own settings behind on PCs with Windows 11's Administrator
  Protection turned on.

### Known issues
- If Nexus loses its connection to Auris Service during a firmware update, the Firmware tab shows that the Pod is
  updating but not how far along it is, until the next step of the update.

<a id="v0.6.0-beta.1"></a>

## [0.6.0-beta.1] — 2026-10-03

### Added
- Pod firmware updates from Auris Nexus. When a newer firmware is published, Nexus tells you and offers to install
  it; the Pod's Firmware tab shows what is installed, what is available, and the update as it runs. A Pod with older
  firmware asks you once to press BOOT + RESET on it, and the update carries on by itself. If a new firmware does not
  start properly, the Pod goes back to the one it had.
- While the firmware is not yet public, Nexus can sign in to GitHub to download it, like the light installer.

### Known issues
- Downloaded firmware files are kept in `%ProgramData%\Auris\firmware` after the update, about 1 MB each.
- If Nexus loses its connection to Auris Service during an update, the Firmware tab shows that the Pod is updating but
  not how far along it is, until the next step of the update.

<a id="v0.5.0-beta.1"></a>

## [0.5.0-beta.1] — 2026-10-02

### Added
- Notifications: Auris tells you when something needs your attention, wherever you are in the app, with a bell in
  the title bar that keeps the list. The first one warns when Auris has stopped finding Pods or sound cards, with a
  button to restart that search.

### Fixed
- If Auris stops finding Pods or sound cards, it notices and can start looking again, instead of silently missing
  them until it is restarted.
- Two identical sound cards keep their pairings when one is unplugged and plugged back in, or turned off and on in
  Windows' sound settings.
- Dragging the volume on a Pod no longer lets the sound card lag behind and keep catching up after you stop.
- Disabling a Pod in Windows' Device Manager no longer risks an error inside Auris Service.

<a id="v0.4.0-beta.1"></a>

## [0.4.0-beta.1] — 2026-10-01

### Added
- A Reconnect button beside a connected Pod's status. If the Pod shows it can't reach the service while Auris says
  it's connected, this brings it back without unplugging it.

### Changed
- On a Pod's own page, a Pod with no card shows an "unlinked" symbol instead of "+", which is kept for the Dashboard,
  where clicking it starts pairing.
- Every page keeps its header in view: only what is below it scrolls, fading out under it.
- Pod and sound card pages share one header: the title and the tabs sit at the same heights on both, the tabs sit
  beside a Pod's widget instead of under it, and a warning about the Pod no longer pushes the tabs down. Tabs that
  don't fit scroll sideways — with the arrows, the wheel or by dragging — and always stop with a whole tab beside
  the arrow.
- Developer tools: the trace marks a volume or mute change injected from the Debug tab, so it can be told apart from
  a real touch on the Pod.
- The log records why a Pod's USB connection ended when it is unplugged.

### Fixed
- On the Dashboard, clicking the round widget in a Pod's card now opens that Pod, or pairing when it has no card
  yet.

<a id="v0.3.0-beta.2"></a>

## [0.3.0-beta.2] — 2026-09-30

### Added
- Auris has its own logo: on the app, its window, the taskbar, its shortcuts and the installer.

### Changed
- A slightly taller title bar, with the logo lined up above the side bar.

<a id="v0.3.0-beta.1"></a>

## [0.3.0-beta.1] — 2026-09-29

### Added
- An **Info** page, at the bottom of the side bar: versions, what's new, where to report a problem, and the licences
  of the components Auris uses. One button copies it all for a bug report.
- Setting descriptions are now translated too.

### Changed
- Shorter, clearer wording everywhere. Sound cards are labelled **Input** and **Output**; the option that follows
  Windows is called **System**; a Pod without a card is **Not paired**.
- Sound cards now simply show whether they are **Connected**, **Paired** or **Disconnected**.
- A Pod you haven't named is called **Auris Pod**, as on its own screen.
- Settings no longer carries a note about developer builds.
- Pairing lists are easier to read: each row shows the state of its own device, and one already paired elsewhere shows
  only the name of what it's paired with.
- Buttons are shorter, and some are now just an icon, with the word shown when you hover over it.
- Italian: "accoppia" is now used everywhere for pairing.

### Fixed
- The side bar closes when the pointer leaves the window from it, instead of staying open.
- Text and icons inside buttons, badges and radio buttons are properly centred.
- In the developer tools, the selected position of the trace panel is now easy to see.
- In the developer tools, a Pod you disconnect comes back when you press Rescan, without unplugging it.

<a id="v0.2.0-beta.1"></a>

## [0.2.0-beta.1] — 2026-09-25

**Needs Auris Pod firmware 0.2.0 or later.** A Pod on older firmware shows as incompatible until it is updated.

### Added
- Your Pod's name now appears on the Pod's own screen.
- The installer asks which Start menu folder to use.

### Fixed
- No more brief "not responding" warning on the Pod with sound cards that are slow to report a change.

<a id="v0.1.0-beta.2"></a>

## [0.1.0-beta.2] — 2026-09-25

### Added
- Auris Nexus is available in **Italian**, and the language can be changed from Settings without restarting. The
  installer lets you choose which languages to install.
- A sound card now has its own page, with a **General** and a **Pairing** tab, and you can move between a Pod and its
  card with one click from either side.
- The whole card on the Dashboard opens its Pod.
- Auris Nexus remembers its window size and position.
- Auris Nexus keeps its own log file. Log settings now apply to Auris Service and Auris Nexus together.

### Changed
- A new look: new icons, a calmer neutral colour scheme, and a slightly larger interface.
- Auris Nexus now uses Windows' own window frame, so it snaps, resizes and rounds its corners like any other app.
- A muted input card shows a muted microphone instead of a muted speaker.

### Fixed
- A thin see-through band at the top of the window is gone.
- Long names are cut short with "…" instead of breaking the layout.

<a id="v0.1.0-beta.1"></a>

## [0.1.0-beta.1] — 2026-09-22

The first beta.

### Added
- **Auris Service** runs in the background and lets an Auris Pod mute, unmute and set the volume of the sound card
  it's paired with — microphones included, which usually have no keys of their own.
- **Auris Nexus**: see your Pods and sound cards, pair a Pod with a card, rename them, and change settings. Light and
  dark themes.
- **Auris Setup**: a full installer, and a small one that downloads the latest release.
- The Pod works as soon as it's plugged in: no driver to install.

[Unreleased]: https://github.com/JHack93/Auris/compare/v1.0.1...HEAD
[1.0.1]: https://github.com/JHack93/Auris/releases/tag/v1.0.1
[1.0.0]: https://github.com/JHack93/Auris/releases/tag/v1.0.0
[1.0.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v1.0.0-beta.1
[0.14.2-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.14.2-beta.1
[0.14.1-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.14.1-beta.1
[0.14.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.14.0-beta.1
[0.13.1-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.13.1-beta.1
[0.13.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.13.0-beta.1
[0.12.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.12.0-beta.1
[0.11.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.11.0-beta.1
[0.10.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.10.0-beta.1
[0.9.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.9.0-beta.1
[0.8.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.8.0-beta.1
[0.7.2-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.7.2-beta.1
[0.7.1-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.7.1-beta.1
[0.7.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.7.0-beta.1
[0.6.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.6.0-beta.1
[0.5.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.5.0-beta.1
[0.4.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.4.0-beta.1
[0.3.0-beta.2]: https://github.com/JHack93/Auris/releases/tag/v0.3.0-beta.2
[0.3.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.3.0-beta.1
[0.2.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.2.0-beta.1
[0.1.0-beta.2]: https://github.com/JHack93/Auris/releases/tag/v0.1.0-beta.2
[0.1.0-beta.1]: https://github.com/JHack93/Auris/releases/tag/v0.1.0-beta.1
