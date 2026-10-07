# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): a package update; the light variant's update path, including a sign-in during `/QUICK` (needs an older published light installer). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06).
- **Firmware progress after a reconnect** (known issue since 0.6.0-beta.1, [§11](11-updates.md)): if Nexus loses the pipe during a firmware update, the Firmware tab shows the Pod updating but not its progress until Service's next phase push.
- **Restart through the SCM** ([§10](10-settings-logs.md)): the restart-required prompt's Service path is unexercised on an installed build.
- **Window behaviour by hand**: resize/snap/maximise of the WPF chrome on the user's desktop, including a mixed-DPI one ([§3.5](03-lifecycle.md)).
- **Not yet reached by a UI pass**: a Release build's window seen by eye (verified structurally only: dev types absent from the binary); injection end to end on a real Pod; the `list-rejected` strip with a genuinely refused device.
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
