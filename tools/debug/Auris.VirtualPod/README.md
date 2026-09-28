# Virtual Pod

A console that presents itself to Auris Service as an Auris Pod through the debug bridge (`src/Auris.Service/CLAUDE.md` §9, §9.1), with no hardware or firmware. It is a protocol surface, not an emulator: every frame it sends corresponds to a typed command, and received frames are only printed.

It needs an Auris Service built with `AURIS_DEBUG_BRIDGE` (the `Debug` configuration only: neither `Release` nor `Dev-Release` contains the bridge, `src/Auris.Service/CLAUDE.md` §18.3) and started with `Auris:DebugBridge:Enabled = true` (already on in the Development environment).

```
dotnet run --project src/Auris.Service
dotnet run --project tools/debug/Auris.VirtualPod -- --serial VPOD-1
```

Options: `--serial` (required, no default), `--pipe <service command pipe name>` (default `Auris.Service.Dev`), and `--vid`/`--pid` in hex to impersonate a device that is not an Auris Pod.

A typical session (the version numbers are only illustrative; `Handshake` takes the protocol version the Service expects, currently 2):

```
<< HandshakeRequest
Handshake 2 0.4.0
<< StateSync Volume=0 Muted=0 Flags=None        (orphaned)
ChangeStart
VolumeChanged 2500                               (wire value: basis points, 0-10000)
ChangeEnd
status
exit
```

`help` lists the full catalog, and `raw <hex>` sends arbitrary bytes, including malformed ones.

`Auris.VirtualPod.Client` is the shared library (connection, preamble, frame send/receive) used by both this console and the tests in `tests/Auris.Service.Tests/DebugBridge/`.
