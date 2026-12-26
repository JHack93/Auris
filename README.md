# Auris

**A hardware mute button and volume control for Windows, microphones included.** [Download the latest release](https://github.com/JHack93/Auris/releases/latest)

A software ecosystem built around **Auris Pod**, a custom device based on the Waveshare RP2350 Touch AMOLED 1.43". It lets you mute/unmute and adjust the volume of a Windows audio device straight from the device's display, kept in real-time sync with the state on the PC. The emphasis is on **input devices (microphones)**, which usually have no dedicated hardware media keys.

## What you need

- A PC running Windows 10 2004 or later.
- An **Auris Pod**: the [Waveshare RP2350 Touch AMOLED 1.43"](https://www.waveshare.com/wiki/RP2350-Touch-AMOLED-1.43) board (sold by Waveshare and its resellers), plus a USB-C cable. The board needs no soldering or case to work.

## Getting started

1. Download the latest `Auris-Setup-<version>.exe` from the Releases page and run it. Until releases are code-signed, Windows SmartScreen may warn that the publisher is unknown: choose **More info → Run anyway**.
2. Open **Auris Nexus** from the Start menu.
3. Plug in the board. If it is blank, use **Create Pod** in Nexus to turn it into an Auris Pod; if it already runs Auris, it is detected on its own.
4. Pick the audio device the Pod controls. Tap the middle of the Pod to mute or unmute it, and drag the arc around it to set the volume.

## Components

| Project | Description | Stack |
|---|---|---|
| [Auris Pod](src/Auris.Pod) | Device firmware | Pico SDK (C/C++), TinyUSB, LVGL 8.4 |
| [Auris Service](src/Auris.Service) | Windows Service, the orchestrator and the only owner of real state | C# / .NET 10 |
| [Auris Nexus](src/Auris.Nexus) | Companion app for configuration and monitoring | C# / .NET 10, Blazor Hybrid on WPF |
| [Auris.Contracts](src/Auris.Contracts) | Command/DTO and protocol types shared by Service and Nexus | C# / .NET 10 |
| [Auris Setup](src/Auris.Setup) | Installer (full and light) for Service and Nexus | Inno Setup 6, PowerShell |

Each component has isolated responsibilities:

- **Auris Pod** is the on-device quick interface: a mute toggle in the middle, an arc slider for the volume around it, and a swipe-down settings panel (display, orientation, language, info). It talks to the PC as a vendor-class USB device that Windows recognises with no driver install (a single non-composite WinUSB interface, bound through Microsoft OS 2.0 descriptors).
- **Auris Service** owns all the logic. It handles N Pods at once, keeps the Pod ↔ audio device mapping, and listens to Windows audio events and to the Pods' USB events. Everything is event-driven, with no polling. It exposes the ecosystem's only command surface, a single named pipe used by Nexus and, for manual use, by a raw PowerShell session. It keeps running whether or not Nexus is open.
- **Auris Nexus** is the configuration and monitoring GUI the headless service does not have. It is launched on demand and is not tray-resident. It is not meant for quick volume/mute operations, which stay on the Pod or in Windows.
- **Auris Setup** installs Service and Nexus, provisions `%ProgramData%\Auris` with its ACLs, the `NT SERVICE\AurisService` virtual account and the Event Log source, and bakes the install-time single-user/multi-user choice.

## Installing

Auris runs on Windows 10 2004 or later. Releases are published on this repository's GitHub Releases page:

- **PC software**: `Auris-Setup-<version>.exe` (full, works offline) or `Auris-Setup-Light-<version>.exe` (downloads the rest). Setup installs the .NET Windows Desktop Runtime and, when missing, the WebView2 Runtime. Uninstall from Windows Settings → Apps → Auris. See [src/Auris.Setup/README.md](src/Auris.Setup/README.md).
- **Pod firmware**: Auris Nexus updates a connected Pod from its Firmware tab, or turns a blank board into an Auris Pod with Auris Pod Creator ("Create Pod"). By hand: hold BOOTSEL, plug in, copy the release's `.uf2` onto the drive that appears.

What changed in each release: [CHANGELOG.md](CHANGELOG.md) (PC software) and [src/Auris.Pod/CHANGELOG.md](src/Auris.Pod/CHANGELOG.md) (firmware).

## Release variants

Every PC-side component builds in three configurations. **Release** is what a normal user gets. **Dev-Release** is a release build that also carries the developer surface (injection, per-Pod tunables, the trace terminal). **Debug** adds the debug bridge, which lets a Virtual Pod stand in for hardware. Dangerous or developer-only commands are absent from a normal release rather than blocked by an elevation check.

The Pod firmware has the same three builds. Only the dev builds carry the developer tools; every build runs at 220 MHz, above the RP2350's rated 150 MHz.

Releases carry the normal variant only. Dev-Release builds are built from source (`-c Dev-Release`; for firmware, `tools/release/build-pod-release.ps1 -Local`); releases up to 1.0.0-beta.1 also published them. A PC has one Auris installation: installing the other variant switches it, and Nexus offers updates of the variant installed, so a Dev-Release installation finds no newer release.

## Repository structure

```
Auris/
├── docs/
│   ├── root/               ecosystem chapters: interoperability, repository structure, open items
│   ├── service/ pod/ nexus/ setup/   each component's chapters, one file per section
│   └── clipboard/          temporary notes for work in progress
├── src/
│   ├── Auris.Pod/          RP2350 firmware (includes vendored LVGL)
│   ├── Auris.Service/      Windows Service
│   ├── Auris.Nexus/        companion app
│   ├── Auris.Contracts/    shared DTOs and generated protocol types
│   └── Auris.Setup/        installer (Inno script + provisioning scripts)
├── tests/                  .NET test projects, plus the Pod test bench
└── tools/
    ├── debug/              isolated debug/test mini-projects (Virtual Pod, …)
    ├── icon-gen/           generator for the Pod's icon and text fonts
    ├── protocol-gen/       Pod ↔ Service protocol schema and code generator
    └── release/            builds and publishes GitHub releases
```

## Documentation

`CLAUDE.md` at the root is the index to the architecture, the contracts between components and the rules that always apply; each component has its own `CLAUDE.md` index. The chapters themselves live in `docs/` (`docs/root/`, `docs/<component>/`).

## Development order

1. **Auris Service**, the foundation the others integrate against
2. **Auris Pod**, the device firmware
3. **Auris Nexus**, the companion app
4. **Auris Setup**, which packages the finished set

## Building

- .NET side (needs the .NET 10 SDK): `dotnet build Auris.slnx` (must stay at zero warnings) and `dotnet test Auris.slnx`. Pass `-c Release`, `-c Dev-Release` or `-c Debug`.
- Firmware: see [src/Auris.Pod/README.md](src/Auris.Pod/README.md).
- Releases: `tools/release/` (see [setup §8](docs/setup/08-release-pipeline.md) and [pod §7.1](docs/pod/07-toolchain-build.md)).

## Reference material

Datasheets, schematics and the official Waveshare demo project are kept outside this repository and consulted as a reference during firmware work.

## Status

Released (1.0). Service, Pod and Nexus run together against real hardware, and the full installer has been verified through install, upgrade, repair and uninstall. Open items are tracked in each document's open-items chapter (`docs/root/09-open-items.md` and one per component), listed in its `CLAUDE.md` index.

## Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org). Releases are built from this repository by GitHub Actions. Roles: committer, reviewer and approver are all the repository owner, [JHack93](https://github.com/JHack93), the only person with write access; every release is approved by hand before it is signed. Firmware `.uf2` files are not Authenticode-signed.

**Privacy.** Auris collects and sends no telemetry and no personal data. It uses the network only to download:

- Auris Nexus and Auris Setup contact GitHub (`api.github.com` and release downloads) to find and download updates, firmware and language packs; Nexus checks at startup and when a Pod connects, per its update-check setting. See the [GitHub General Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).
- Auris Setup downloads Microsoft's .NET and WebView2 runtimes from Microsoft when they are missing, and Auris Nexus draws its window with Microsoft Edge WebView2. See the [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement).

## Licence

Auris is free software under the [GNU General Public License v3.0 or later](LICENSE) (`GPL-3.0-or-later`): you may use, study, change and share it, and any version you distribute must stay under the GPL with its source. Third-party components keep their own licences ([NOTICE](NOTICE)).

**The name and logo are not covered by the licence.** "Auris", "Auris Pod", "Auris Service", "Auris Nexus", "Auris Setup" and the Auris logo stay reserved: a modified version you distribute needs its own name and logo, and must not look like it comes from this project. Saying it is based on Auris is fine.

Auris is designed and maintained by JHack93 and developed with substantial help from AI coding assistants (Claude); every change is directed and reviewed by the maintainer. The `CLAUDE.md` files are the instructions those assistants work from.

This repository does not accept contributions: you are welcome to fork it and build your own version.
