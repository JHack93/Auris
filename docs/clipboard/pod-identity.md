Pod identity by image — remaining checks
Belongs to: root §5.8 and §9, service §6.1 and §23.4, pod §10.8, nexus §11. Built 2026-10-08; decisions and the hardware results are in those chapters.

Checked on a real Pod 2026-10-08 (development Service through its pipe): every Service-side case. Still owed:

- [ ] Nexus by eye: a Pod *in its loader* on the Dashboard and the Pods page, its Firmware tab offering Reinstall; Auris Pod Creator's cards and "Show existing Pods" filter following the image; the erase warning only for an Auris image.
- [ ] A board held by another program (picotool) during detection: listed *in use*, and a saved Pod's entry not shown in its loader.
- [ ] A real unplug and Service restart after Forget on a connected Pod (checked with `drop-pod` and `re-enumerate`, and in the flow tests).

When done: drop the root §9 item's "checks owed" part (keeping the wording questions) and delete this file.
