# Auris Service

Windows Service (C#/.NET 10) — il cuore dell'ecosistema Auris.

## Responsabilità

- Orchestratore multi-Pod: mantiene la mappatura Pod ↔ scheda audio e, per ogni coppia gestita, iscrive le responsabilità astratte competenti agli eventi rilevanti (audio, USB)
- Comunicazione con i Pod via USB (classe vendor), interamente **event-driven** — nessun polling
- Gestione delle schede audio Windows via Core Audio API (`IMMDeviceEnumerator`, `IAudioEndpointVolume`, `IMMNotificationClient`), **event-driven** — nessun polling
- Espone l'unica superficie di comandi shell (utilizzabile da PowerShell/cmd) dell'intero ecosistema:
  - comandi normali: stato, associazioni, configurazioni
  - comandi privilegiati (richiedono sessione elevata): forzatura di variazioni per test/debug
- Persistenza configurazioni su file (no motori di database residenti), in `%ProgramData%\Auris`
- Gira in autonomia indipendentemente da Auris Nexus

## Stack

- .NET 10
- CsWin32 per l'interop verso Core Audio API

## Stato

In sviluppo — primo componente dell'ecosistema ad essere implementato.
