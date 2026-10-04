# Auris

A software ecosystem built around **Auris Pod**, a custom device based on the Waveshare RP2350 Touch AMOLED 1.43". It lets you mute/unmute and adjust the volume of a Windows audio device straight from the device's display, kept in real-time sync with the state on the PC. The emphasis is on **input devices (microphones)**, which usually have no dedicated hardware media keys.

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

## Release variants

Every PC-side component builds in three configurations. **Release** is what a normal user gets. **Dev-Release** is a release build that also carries the developer surface (injection, per-Pod tunables, the trace terminal). **Debug** adds the debug bridge, which lets a Virtual Pod stand in for hardware. Dangerous or developer-only commands are absent from a normal release rather than blocked by an elevation check.

The Pod firmware has the same three builds. Only the dev builds carry the developer tools and run above the rated 150 MHz clock.

Betas are Dev-Release only.

## Repository structure

```
Auris/
├── docs/
│   └── clipboard/          scratch notes and design history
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

`CLAUDE.md` at the root is the index to the architecture, the contracts between components and the rules that always apply; each component has its own `CLAUDE.md` index. The chapters themselves live in `docs/` (`docs/root/`, `docs/<component>/`).

## Development order

1. **Auris Service**, the foundation the others integrate against
2. **Auris Pod**, the device firmware
3. **Auris Nexus**, the companion app
4. **Auris Setup**, which packages the finished set

## Building

- .NET side: `dotnet build Auris.slnx` (must stay at zero warnings) and `dotnet test Auris.slnx`. Pass `-c Release`, `-c Dev-Release` or `-c Debug`.
- Firmware: see [src/Auris.Pod/README.md](src/Auris.Pod/README.md).
- Releases: `tools/release/` (see [setup §8](docs/setup/08-release-pipeline.md) and [pod §7.1](docs/pod/07-toolchain-build.md)).

## Reference material

Datasheets, schematics and the official Waveshare demo project are kept outside this repository and consulted as a reference during firmware work.

## Status

Beta. Service, Pod and Nexus are implemented and run together against real hardware, and the full installer has been verified through install, upgrade, repair and uninstall. Open items are tracked in each component's `CLAUDE.md`.
