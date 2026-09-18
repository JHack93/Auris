# Protocol Generator

Unica fonte di verità per il protocollo Pod↔Service (root `CLAUDE.md` §5.4): `schema/control_protocol.yaml` descrive catalogo messaggi, ID, campi e costanti; `generate.py` genera entrambi i lati da quello schema, mai scritti a mano:

- `src/Auris.Contracts/Protocol/ControlMessages.g.cs` (C#, usato da Auris Service e Auris Nexus)
- `src/Auris.Pod/generated/auris_protocol.h` (C, usato dal firmware)

## Quando eseguirlo

A mano, ogni volta che `schema/control_protocol.yaml` cambia. Non è agganciato alla build (CMake e MSBuild restano disaccoppiati, root CLAUDE.md §5.4) — l'output generato va committato.

```
pip install pyyaml   # una tantum
python tools/protocol-gen/generate.py
```

Dopo la rigenerazione: `dotnet build Auris.slnx` (deve restare a 0 warning) e ricompilare `src/Auris.Pod` per verificare che entrambi i lati compilino ancora.

## Cosa NON copre ancora

- Validazione approfondita della regola di stabilità dei messaggi pinned (`HandshakeRequest`/`Handshake`/`HandshakeRejected`, src/Auris.Service/CLAUDE.md §16.2): oggi il generatore controlla solo range ID e nomi duplicati, non che un campo pinned non sia stato riordinato rispetto a una versione precedente dello schema.
- Nessun controllo automatico di "output generato disallineato dallo schema" in CI.
