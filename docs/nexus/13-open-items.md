# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): a package update; the light variant's update path, including a sign-in during `/QUICK` (needs an older published light installer). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06).
- **Restart through the SCM** ([§10](10-settings-logs.md)): the restart-required prompt's Service path is unexercised on an installed build.
- **Bug: changing a mirrored setting (the log levels) replaces the Settings page with the error panel** ([§10](10-settings-logs.md)). Service accepts the value and both files end up right, but `SettingsView.ApplyAsync` and `SettingsMirror`'s `setting-changed` handler both call `LocalSettingsStore.SetAsync` at once; the two `SaveAsync` calls race on `settings.json.tmp`, the page's loses with an `IOException`, and `SettingsPage` catches only `NexusCommandException`, so it reaches the `SafeRegion`. Found on 0.10.0-beta.1 Release, 2026-10-10.
- **Bug: double-clicking the title bar does not restore a maximised window** ([§3.5](03-lifecycle.md)); double-click to maximise works. Found by hand on 0.10.0-beta.1 Release, 2026-10-10.
- **Window behaviour on a mixed-DPI desktop** ([§3.5](03-lifecycle.md)): moving between monitors of different scaling is unchecked (single-monitor machine). Everything else passed by hand on 0.10.0-beta.1 Release, 2026-10-10: frame, resize, minimum size, Snap, maximise, minimise/restore, reopening at the saved size and position.
- **Not yet reached by a UI pass**: injection end to end on a real Pod; the `list-rejected` strip with a genuinely refused device. (A Release window by eye passed 2026-10-10: no developer surface, browser keys/menus/zoom off, field editing shortcuts on.)
- **Pod build type by eye** ([§11](11-updates.md), built 2026-10-09): the normal-Nexus warning before updating a Pod that runs developer firmware (unit-tested only).
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
