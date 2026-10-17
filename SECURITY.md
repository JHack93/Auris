# Security policy

## Supported versions

Only the latest release of each component (PC software and Pod firmware) receives fixes. Auris is a beta until 1.0.0; older betas are not patched.

## Reporting a vulnerability

Please report security problems privately, not in a public issue: use GitHub's **Report a vulnerability** button on the repository's Security tab (private vulnerability reporting).

Include the component and version (Auris Nexus shows it on its Info screen), what you did, and what you expected. You will get an answer as soon as the maintainer can give one; this is a one-person hobby project, so there is no fixed response time.

## Scope

Auris Service runs as `NT SERVICE\AurisService` and exposes one named pipe to local users; the Pod is a USB device. Reports about that surface, the installer, or the update path are in scope. Problems in third-party components (Windows, .NET, Pico SDK, TinyUSB, LVGL) belong with their own projects.
