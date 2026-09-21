# Virtual Pod

Console che si presenta ad Auris Service come un Auris Pod attraverso il debug bridge (src/Auris.Service/CLAUDE.md §9, §9.1), senza hardware né firmware. È una superficie di protocollo, non un emulatore: ogni frame inviato corrisponde a un comando digitato, e i frame ricevuti vengono solo stampati.

Richiede un Auris Service compilato con `AURIS_DEBUG_BRIDGE` (solo la configurazione `Debug`: né `Release` né `Dev-Release` contengono il bridge — src/Auris.Service/CLAUDE.md §18.3) e avviato con `Auris:DebugBridge:Enabled = true` (già attivo nell'ambiente Development).

```
dotnet run --project src/Auris.Service
dotnet run --project tools/debug/Auris.VirtualPod -- --serial VPOD-1
```

Opzioni: `--serial` (obbligatorio, nessun default), `--pipe <nome della pipe comandi del servizio>` (default `Auris.Service.Dev`), `--vid`/`--pid` in esadecimale per simulare un dispositivo che non è un Auris Pod.

Sessione tipica:

```
<< HandshakeRequest
Handshake 1 0.1.0
<< StateSync Volume=0 Muted=0 Flags=None        (orphaned)
ChangeStart
VolumeChanged 2500                               (valore sul filo: basis point, 0-10000)
ChangeEnd
status
exit
```

`help` elenca il catalogo completo; `raw <hex>` invia byte arbitrari, anche malformati.

`Auris.VirtualPod.Client` è la libreria condivisa (connessione, preamble, invio/ricezione frame) usata sia da questa console sia dai test in `tests/Auris.Service.Tests/DebugBridge/`.
