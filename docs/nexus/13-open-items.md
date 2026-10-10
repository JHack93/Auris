# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): a package update; the light variant's update path, including a sign-in during `/QUICK` (needs an older published light installer). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06).
- **Show the Pod's firmware build type** (user, 2026-10-10): Pod Detail's header and the Firmware tab show only the version (`Firmware 0.8.0`), never whether the Pod runs the standard or the developer build, although `PodInfo.BuildType` carries it ([§11](11-updates.md)). Where and how it is shown (an unknown build counts as Release) is to be decided.
- **Window behaviour on a mixed-DPI desktop** ([§3.5](03-lifecycle.md)): moving between monitors of different scaling is unchecked (single-monitor machine). Everything else passed by hand on 0.10.0-beta.1 Release, 2026-10-10: frame, resize, minimum size, Snap, maximise, minimise/restore, reopening at the saved size and position.
- **Not yet reached by a UI pass**: the `list-rejected` strip with a genuinely refused device. (Passed 2026-10-10: a Release window by eye — no developer surface, browser keys/menus/zoom off, field editing shortcuts on; injection end to end on a real Pod, [§7.2](07-release-variants.md).)
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
