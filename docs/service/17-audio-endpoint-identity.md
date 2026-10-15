# 17. Audio Endpoint Identity (v1, decided)

Decided and built 2026-09-13/14. Raw Core Audio endpoint IDs (`IMMDevice::GetId()`) are not used as the persisted identity — they can regenerate on driver reinstall and, for some devices, on a different USB port.

**Not to be confused with [§16.4](16-pod-protocol.md)'s `AudioName` wire message**, which broadcasts identity *to the Pod* over the control channel. This section is about how Service recognizes an endpoint as the *same* endpoint across reconnects, independently of anything sent over the wire.

**Goals (user, 2026-09-13).** Recognize every endpoint the OS can tell apart, every time: sibling endpoints of one device — opposite flows (a headset's speakers and microphone) and several of the same flow (an onboard card's analog and digital outputs, a professional DAC's outputs) — and two different devices with the same name connected at once. Recognition must survive renames, since names are user-editable in Windows Sound settings (and presented to the user, e.g. in Nexus, for pairing). A replacement unit may take over an absent one's association. The concrete combination of signals below was chosen and verified by Claude on the user's delegation ("use all small OS data… build the combination that you think is the most solid for our scope"). The first cascade (2026-09-13: hardware serial → Container ID → FriendlyName) used an editable name and could not separate siblings; it was rebuilt 2026-09-14 on non-editable facts only, with the slot in every key, once checked on real hardware that Windows' own sibling discriminator is the endpoint's slot and that a Sound-settings rename changes only `PKEY_Device_DeviceDesc`.

## 17.1 Identity Key and Snapshot

`Audios` (Device Registry, [§3.1](03-macro-architecture.md)) and `PersistedAudio` (Persistence Manager, [§3.7](03-macro-architecture.md)) are keyed by a **Service-generated GUID**. It is assigned when an endpoint is first discovered, so an unpaired endpoint can already be named in commands, but persisted only once the endpoint is "used" — the same [§6.1](06-entity-lifecycle.md) Persistence Trigger Rule as every other entity; an endpoint that vanishes unused is forgotten, and gets a new GUID if it returns. The raw Core Audio endpoint ID is a live-only, session-scoped fact ("which physical endpoint this GUID currently resolves to, if any") — never persisted.

Alongside the GUID, Service persists an identity snapshot of small facts Windows exposes about the endpoint. **Only facts a user cannot edit take part in recognition:**

| Fact | Source | Role |
|---|---|---|
| Flow | `IMMEndpoint::GetDataFlow` | Part of every key |
| Slot | Device Topology: reference string of the kernel-streaming filter the endpoint connector is wired to (`\waveout2`, `\global`), and the local ID of that filter pin | Where the endpoint sits inside its device. Driver-defined, so it separates siblings independently of names, ports and reboots |
| Hardware instance ID | Configuration Manager walk from the device of the topology filter the endpoint is wired to — the endpoint node's parent — falling back to the endpoint's device node (§17.3) | Serial (when genuine), location (always), model (without the instance segment) |
| Container ID | `PKEY_Device_ContainerId` from the endpoint's property store, falling back to its device node | Same physical device, when usable (§17.3) |
| Form factor | `PKEY_AudioEndpoint_FormFactor` | Stands in for the slot after a driver change |
| Adapter name | `PKEY_DeviceInterface_FriendlyName` ("Logitech G635/G633s Gaming Headset") | Product, when the hardware node is unknown. Set by the driver, not renamable in Sound settings |
| Endpoint name | `PKEY_Device_DeviceDesc` ("Headset G635") | **Display only** — user-editable |
| Friendly name | `PKEY_Device_FriendlyName` | **Display only** — Windows composes it as "endpoint name (adapter name)"; Service reads the two halves as separate properties rather than parsing that display format |

## 17.2 Match Cascade

Tiers, tried in order. Every key includes Flow.

| # | Tier | Key | Recognizes |
|---|---|---|---|
| 1 | `HardwareSerial` | genuine hardware instance ID + slot | The same unit, in any port |
| 2 | `ContainerId` | usable Container ID + slot | The same unit (for a device without a serial Windows derives it from the port, so it then behaves like tier 3) |
| 3 | `Location` | full hardware instance ID, synthesized or not + slot | The same unit in the same place — how Windows itself tells two identical serial-less devices apart |
| 4 | `Model` | hardware instance ID without its instance segment (`USB\VID_046D&PID_0A89`) + slot | Another unit of the same model, or a serial-less unit moved to another port: a **replacement** takes over |
| 5 | `AdapterName` | adapter name + slot | The same product, when no hardware node could be resolved (e.g. a virtual device) |
| 6–8 | `…ByFormFactor` | tiers 1–3's device part + form factor, no slot | The same unit after a driver change renumbered its filters and pins |

Names never appear in a key, so a rename — while Service runs or while it is stopped — changes nothing about recognition.

**Driver reinstall, verified live 2026-10-12** (installed Service, built-in Realtek array microphone paired to a Pod): the audio device was removed and rescanned (`pnputil /remove-device`, `/scan-devices`). Windows issued a new endpoint ID and renamed the adapter ("3- Realtek(R) Audio" → "Realtek(R) Audio"); the slot stayed `\rtmicinssttopo#65537`. Service resolved the new endpoint to the same persisted entity within seconds, refreshed its name, kept the pair, and Pod mute/unmute drove the microphone. Instance ID (synthesized) and slot both unchanged, so the match is `Location`, not the `…ByFormFactor` fallback; that fallback stays untested live, since this driver does not renumber its filters.

**Resolution is global and unambiguous.** Every present endpoint not bound to a persisted entity is resolved against every absent persisted entity in one pass, tier by tier. At each tier an endpoint and an entity are matched only when **each is the only one on its side with that key**: two present endpoints that could claim the same entity, or two entities one endpoint could be, are ambiguous — they wait for a later tier or stay unmatched, never a guessed reassignment (the user's rule of 2026-09-13, "for any strategy we'll use"). Matches leave the pool before the next tier, so a strong match can resolve what is ambiguous further down (a kept unit matched by serial no longer blocks a replacement of its absent twin by model). The pass runs after every arrival, every departure (a departure can lift an ambiguity) and at bootstrap, so the outcome never depends on the order Windows reports endpoints in. Present endpoints already bound to their own persisted entity do not compete. An ephemeral entity carries nothing saved, so absorbing it into the persisted entity it resolves to loses nothing; its ID is announced removed.

A match refreshes the persisted snapshot with the freshly observed values (§17.4), keeping the last known value of anything not observed this time.

## 17.3 Signals and Heuristics

- **Genuine serial.** The hardware instance ID's trailing segment is either a device-reported serial or a Windows-synthesized, topology-derived placeholder (`6&2ee9cfa9&0&0001`). The synthesized form always joins fields with `&`; a serial never contains one. A wrong "synthesized" verdict only demotes the match to tier 3/4. The whole instance ID is the key, never the bare segment, so vendor and product take part.
- **Hardware node.** The endpoint's own property store names only its software device (`SWD\MMDEVAPI\…`), which does not yet exist when an endpoint arrives. Service starts from the device of the topology filter the endpoint is wired to (that node's parent) and walks up with `CM_Get_Parent` to the nearest node that is not a USB interface function (`…&MI_nn\…`): for a composite USB device, the device one level above the interface ([§15.2](15-implementation.md), "Hardware lineage").
- **Unusable Container ID.** `{00000000-0000-0000-ffff-ffffffffffff}` is shared by every device built into the PC, so it counts as absent.
- **Hard limit.** Two identical serial-less units swapped between ports swap identities too — no OS-exposed fact distinguishes them. Windows behaves the same way.

**Observed on the development machine (2026-09-13):**

| Endpoint | Slot | Form factor | Hardware | Recognized by |
|---|---|---|---|---|
| Realtek USB Audio analog output ("Altoparlanti") | `\waveout2#65536` | 1 | `USB\VID_0B05&PID_1B7C\A&2648020B&0&16` (synthesized), system container | `Location` |
| Realtek USB Audio digital output | `\waveout5#65536` | 8 | same | `Location` |
| Logitech G635 speakers (renamed "Headset G635") | `\global#65539` | 1 | `USB\VID_046D&PID_0A89\00000000` — a device-reported but placeholder serial | `HardwareSerial` |
| Logitech G635 microphone (renamed "Headset G635") | `\global#65538` | 4 | same | `HardwareSerial` |
| Logitech StreamCam microphone | `\global#65537` | 4 | `USB\VID_046D&PID_0893\F2A37825` | `HardwareSerial` |
| NVIDIA HDMI (MAG 341C OLED) | `\topo01#65537` | 9 | synthesized, real (monitor) container | `ContainerId` (by the keys; not persisted in the restart test) |

The two G635 endpoints now carry the identical friendly name; the registry history of the Realtek card shows the Microsoft inbox driver's layout, all jacks on one `\msft_wave` filter with distinct pins — the slot separates siblings under both driver models. Verified on the real service: after naming the four sibling endpoints and restarting, each returned to its own audio ID by the tiers above.

## 17.4 Live Metadata Freshness

Audio Watcher's system-wide `IMMNotificationClient` registration ([§3.3](03-macro-architecture.md)) carries `OnPropertyValueChanged`; changes of the name properties (`PKEY_Device_FriendlyName`, `PKEY_Device_DeviceDesc`) on **any** known endpoint make the backend re-read it and, if anything changed, re-report it as an idempotent arrival — no per-endpoint subscription. Device Registry refreshes the display names and the persisted snapshot; for a paired endpoint, the Orchestrator's availability refresh re-sends `AudioName` when the name the Pod shows changed ([§16.4](16-pod-protocol.md)).

## 17.5 No Reconciliation UX

An ambiguous match is resolved silently: the endpoint is treated as new, and a Pod paired to the unmatched entity is re-paired by the user in Auris Nexus (user, 2026-10-15). No screen asks a human to pick. The case needs identical serial-less units, or a replacement while two of its model are absent; a single device never hits it, and a re-pair costs less than a cross-component confirmation flow.
