# Auris

Ecosistema software per **Auris Pod**, un dispositivo custom basato su Waveshare RP2350 Touch AMOLED 1.43" che permette di controllare mute e volume di una scheda audio Windows — in particolare dispositivi di input (microfoni) privi di comandi da tastiera dedicati — direttamente dal display del dispositivo, in sincronia in tempo reale con lo stato sul PC.

## Componenti

| Progetto | Descrizione | Stack |
|---|---|---|
| [Auris Pod](src/Auris.Pod) | Firmware del dispositivo | Pico SDK (C/C++), TinyUSB, LVGL |
| [Auris Service](src/Auris.Service) | Windows Service, orchestratore dell'ecosistema | C# / .NET 10 |
| [Auris Nexus](src/Auris.Nexus) | App companion di gestione (stile Logitech G HUB) | C# / .NET 10, Photino.Blazor |

Ogni componente ha responsabilità isolate:

- **Auris Pod** espone l'interfaccia rapida (area circolare per il mute, slider ad arco per il volume) e comunica col PC come dispositivo USB a classe vendor, riconosciuto in plug&play senza installazione di driver (Microsoft OS 2.0 Descriptors)
- **Auris Service** è l'unico responsabile della logica: gestisce N Pod contemporaneamente, mantiene la mappatura Pod ↔ scheda audio, ascolta gli eventi audio di Windows e quelli USB dei Pod — tutto event-driven, senza polling — ed espone l'unica superficie di comandi (PowerShell/cmd) dell'intero ecosistema. Resta attivo indipendentemente da Nexus.
- **Auris Nexus** è la GUI di configurazione e monitoraggio che il servizio, essendo headless, non possiede. Non serve per le operazioni rapide di volume/mute (quelle restano sul Pod o nell'OS).

## Struttura del repository

```
Auris/
├── src/
│   ├── Auris.Pod/          firmware RP2350
│   ├── Auris.Service/      Windows Service
│   └── Auris.Nexus/        companion app
└── tools/
    └── debug/              mini-progetti di test/debug isolati
```

## Ordine di sviluppo

1. **Auris Service** — fondamenta dell'ecosistema
2. **Auris Pod** — firmware del dispositivo
3. **Auris Nexus** — companion app

## Documentazione di riferimento

Datasheet, schemi elettrici e il progetto demo ufficiale Waveshare sono mantenuti fuori da questo repository, in una cartella di documentazione esterna, e consultati come riferimento durante lo sviluppo del firmware.

## Stato

Progetto in fase iniziale — setup ambiente di sviluppo completato, architettura definita, sviluppo in corso.
