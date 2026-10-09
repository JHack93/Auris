# Virtual Pod

A console that presents itself to Auris Service as an Auris Pod through the debug bridge ([service §9](../../../docs/service/09-debug-bridge.md), [§9.1](../../../docs/service/09-debug-bridge.md)), with no hardware or firmware. It is a protocol surface, not an emulator: every frame it sends corresponds to a typed command, and received frames are only printed.

It needs an Auris Service built with `AURIS_DEBUG_BRIDGE` (the `Debug` configuration only: neither `Release` nor `Dev-Release` contains the bridge, [service §18.3](../../../docs/service/18-release-variants.md)) and started with `Auris:DebugBridge:Enabled = true` (already on in the Development environment).

```
dotnet run --project src/Auris.Service
dotnet run --project tools/debug/Auris.VirtualPod -- --serial VPOD-1
```

Options: `--serial` (required, no default), `--pipe <service command pipe name>` (default `Auris.Service.Dev`), and `--vid`/`--pid` in hex to impersonate a device that is not an Auris Pod.

A typical session (the version numbers are only illustrative; `Handshake` takes the protocol version the Service expects, currently 4, and optionally the build, `release` when left out — developer commands such as injection need `devrelease` or `debug`):

```
<< HandshakeRequest
Handshake 4 0.8.0 devrelease
<< StateSync Volume=0 Muted=0 Flags=None        (orphaned)
ChangeStart
VolumeChanged 2500                               (wire value: basis points, 0-10000)
ChangeEnd
status
exit
```

`help` lists the full catalog, and `raw <hex>` sends arbitrary bytes, including malformed ones.

`Auris.VirtualPod.Client` is the shared library (connection, preamble, frame send/receive) used by both this console and the tests in `tests/Auris.Service.Tests/DebugBridge/`.
