Pod identity by image — hardware checks owed
Belongs to: root §5.8 and §9, service §6.1 and §23.4, pod §10.8, nexus §11. Built 2026-10-08; decisions are in those chapters.

Needs a machine with a Pod attached and a Dev-Release Service and Nexus built from `main`.

- [ ] Flash the new firmware; `picotool info -a` lists nothing new (unknown tag), but Pod Creator shows it as an Auris Pod.
- [ ] BOOTSEL on a saved Pod: the Pod shows *in its loader* on the Pods page **and** the Dashboard; its Firmware tab offers Reinstall.
- [ ] The same board erased (Pod Creator, then unplug mid-install or a picotool erase): the Pod stays *disconnected*; Pod Creator lists it as a plain board by default.
- [ ] A Pod flashed on another PC (or with `state.json` cleared): listed as an Auris Pod, behind "Show existing Pods", with its version.
- [ ] A Pod on firmware 0.6.0–0.8.x (no USB ID entry): recognised by its program name.
- [ ] How long the image check takes through the real loader (log line "Board … in its loader: …"); expected well under a second.
- [ ] Forget while connected: `state.json` loses it at once, the Pod stays listed until unplugged, and a Service restart with it still plugged in saves it again.
- [ ] A Pod held by picotool while Pod Creator detects: listed *in use*, and its saved entry not marked in its loader.

When every box is ticked: drop the "hardware checks owed" part of the root §9 item (keeping the wording questions), write the measured timing into service §23.4, and delete this file.
