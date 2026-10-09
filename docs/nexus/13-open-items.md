# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): a package update; the light variant's update path, including a sign-in during `/QUICK` (needs an older published light installer). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06).
- **Restart through the SCM** ([§10](10-settings-logs.md)): the restart-required prompt's Service path is unexercised on an installed build.
- **Window behaviour by hand**: resize/snap/maximise of the WPF chrome on the user's desktop, including a mixed-DPI one ([§3.5](03-lifecycle.md)).
- **Not yet reached by a UI pass**: a Release build's window seen by eye (verified structurally only: dev types absent from the binary); injection end to end on a real Pod; the `list-rejected` strip with a genuinely refused device.
- **Pod build type by eye** ([§11](11-updates.md), built 2026-10-09): the normal-Nexus warning before updating a Pod that runs developer firmware (unit-tested only); the user's review of the five new Italian strings (pack 9).
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
- **Dashboard device preview: link styling and target** (user, 2026-10-08): an unpaired Pod's preview is wrapped in the `preview-link` anchor (`Pages/Dashboard.razor`), so its labels (e.g. "Update mode") inherit the link underline; the Pods page draws the same preview without it. Two fixes: the preview's labels never take link styling, whatever wraps them; and a Pod in update mode shortcuts to its Firmware tab, not to pairing ([§5.1](05-screens.md)). Listed as a known issue in `CHANGELOG.md`.
