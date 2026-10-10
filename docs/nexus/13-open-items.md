# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App updates — the GitHub sign-in during a light `/QUICK` update is unseen live** ([§11.1–§11.3](11-updates.md)): it only appears when `gh` gives no access, so it needs `gh` logged out on the test PC. The light variant's update path itself passed live (Dev 0.10.0-beta.1 → 0.11.0-beta.1, 2026-10-10: variant kept, cached Setup replaced by the published light installer, packs kept). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06); a package update offered on a manual check and applied with a restart passed live (en 4→5, it 9→10 on 0.10.0-beta.1, 2026-10-10).
- **Window behaviour on a mixed-DPI desktop** ([§3.5](03-lifecycle.md)): moving between monitors of different scaling is unchecked (single-monitor machine). Everything else passed by hand on 0.10.0-beta.1 Release, 2026-10-10: frame, resize, minimum size, Snap, maximise, minimise/restore, reopening at the saved size and position.
- **Not yet reached by a UI pass**: the `list-rejected` strip with a genuinely refused device. (Passed 2026-10-10: a Release window by eye — no developer surface, browser keys/menus/zoom off, field editing shortcuts on; injection end to end on a real Pod, [§7.2](07-release-variants.md).)
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
