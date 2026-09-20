# Pod Test Bench

Console che si presenta a un vero Auris Pod (WinUSB) come farebbe Auris Service, senza il servizio: l'immagine speculare di `tools/debug/Auris.VirtualPod` (quello simula un Pod per Service; questo simula Service per un Pod vero). Standalone, nessuna dipendenza da `Auris.Service` — solo `Auris.Contracts` (tipi di protocollo generati, `PodIdentityPolicy`) e WinUSB via CsWin32.

Vive sotto `tests/` (non `tools/debug/`, riservato ai brick usa-e-getta eliminati una volta catturato il risultato): è un esempio permanente e riutilizzabile.

Serve a validare l'architettura firmware (`src/Auris.Pod/`) end-to-end su hardware reale: enumerazione come **singolo nodo non composito con quattro endpoint** (`src/Auris.Pod/CLAUDE.md` §2.1/§2.3), handshake, e il generatore di interazioni simulate del firmware (`ChangeStart`/delta/`ChangeEnd`) senza che esista ancora una UI reale.

```
dotnet run --project tests/Auris.PodTestBench
```

All'avvio cerca il Pod tramite `PodIdentityPolicy.DeviceInterfaceGuid`, lo apre, **elenca i pipe** e invia subito `HandshakeRequest` (Service inizia sempre, `src/Auris.Service/CLAUDE.md` §16.2), poi stampa ogni frame Pod→Service in arrivo — incluse le sequenze simulate automatiche del firmware.

Il Pod espone quattro pipe su un solo handle WinUSB. Il bench seleziona la coppia **Interrupt** (Control) **per tipo di endpoint**, non per posizione: scegliere "l'ultimo IN / l'ultimo OUT visto" prenderebbe silenziosamente la coppia Bulk, cioè il canale sbagliato senza alcun errore. La coppia Bulk (canale Data) è enumerata ma non ha logica applicativa in v1, e il bench non la usa.

Sessione reale (hardware, 2026-09-18):

```
Opened Pod: VID 0x1209, PID 0x4155, serial 716F4DA814D79F65
Pipes (4):
  0x01  OUT  Interrupt  max 64  interval 1
  0x81  IN   Interrupt  max 64  interval 1
  0x02  OUT  Bulk       max 64  interval 0
  0x82  IN   Bulk       max 64  interval 0
Control channel: OUT 0x01, IN 0x81
Sending HandshakeRequest (Service always initiates, root CLAUDE.md §16.2)...
  -> HandshakeRequest
  <- Handshake: ProtocolVersion=1, FirmwareVersion=0.1.0
  <- ChangeStart
  <- MuteToggled: Muted=1
  <- ChangeEnd
  <- ChangeStart
  <- VolumeChanged: Volume=800
  <- VolumeChanged: Volume=1600
  <- VolumeChanged: Volume=2400
  <- VolumeChanged: Volume=3200
  <- VolumeChanged: Volume=4000
  <- ChangeEnd
> state-sync 3000 on paired audio-available
  -> StateSync
> exit
```

Le due forme di bracket si alternano: quella discreta (`MuteToggled` singolo) e quella continua (cinque delta coalescenti). I delta partono da 800 e salgono di 800 perché il Pod muove dallo stato *confermato da Service*, che all'avvio è 0 finché non arriva il primo `StateSync` — non da un valore indovinato localmente (root `CLAUDE.md` §4.2/§5.1).

Un numero di pipe diverso da quattro localizza subito il guasto nel descriptor set, prima che il traffico di protocollo confonda il quadro.

`help` elenca il catalogo completo dei comandi Service→Pod inviabili a mano (`set-volume`, `set-mute`, `state-sync`, `audio-name`, `service-stopping`, `handshake-reject`, `handshake-request`).

`state-sync` e `audio-name` non inviano un frame grezzo: passano dal simulatore, che possiede il valore. Altrimenti il valore digitato tornerebbe indietro in silenzio al successivo resync o handshake, facendo sembrare rotto un firmware che non lo è. In particolare il simulatore possiede l'identità dell'endpoint (alias e `flow`) e invia `AudioName` **prima** dello `StateSync` che mostra i controlli, sugli stessi trigger di `AurisPair` (`src/Auris.Service/CLAUDE.md` §16.4): `Paired` che si alza — quindi anche dopo ogni handshake — `AudioAvailable` che si alza a Pod già accoppiato, e la rinomina. L'ordine è quello che permette al Pod di sapere *cosa* sta pilotando nel momento esatto in cui i controlli compaiono, e quindi di disegnare l'icona giusta (microfono o altoparlante) invece di indovinarla.
