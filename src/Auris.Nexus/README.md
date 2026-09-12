# Auris Nexus

Companion app (C#/.NET 10 + Photino.NET, UI web HTML/CSS) — pannello di gestione dell'ecosistema Auris, in stile Logitech G HUB.

## Responsabilità

- Gestione di N Pod: associazione Pod ↔ scheda audio, nomi custom, profili/temi
- Dashboard di stato in tempo reale (Pod connesso/scollegato, scheda associata presente/assente, associazioni mancanti, ecc.)
- Espone la GUI che Auris Service, essendo headless, non possiede
- **Non** gestisce operazioni rapide di volume/mute (competenza del Pod stesso o dell'OS)
- Nessuna logica di gestione device: delega tutto al servizio tramite la superficie di comandi che espone
- Predisposizione (non implementata ora) per l'aggiornamento firmware dei Pod

## Stack

- .NET 10
- Photino.NET (shell nativa leggera su WebView2)
- UI: HTML/CSS/JS

## Stato

In sviluppo — terzo componente dell'ecosistema, successivo a Service e Pod.
