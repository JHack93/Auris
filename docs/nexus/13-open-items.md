# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **Notifications must look like their tone** (user, 2026-10-04, next release): an active condition's toast border and the bell's filled state are always danger red (`NotificationItem`'s `active`, `NotificationBell`), from when conditions only meant "something is wrong" — so "Language updates available", an info condition, reads as an error. Style by tone instead (error red, warning amber, info neutral or blue) and give the bell the most severe active tone. The unread badge can stay.
- **The splash ignores the saved theme** (user, 2026-10-05): with Light chosen in Settings, closing and reopening Nexus shows a dark splash, then the main window in the correct light theme. The splash must open in the saved theme like every other window ([§3.3](03-lifecycle.md), [§8.2](08-theming.md)).
- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): an update offered from a published release, Update with a real UAC prompt from an unelevated Nexus, a package update; then the light variant's update path including a sign-in during `/QUICK` (needs an older published light installer).
- **Restart through the SCM** ([§10](10-settings-logs.md)): the restart-required prompt's Service path is unexercised on an installed build.
- **Window behaviour by hand**: resize/snap/maximise of the WPF chrome on the user's desktop, including a mixed-DPI one ([§3.5](03-lifecycle.md)).
- **Not yet reached by a UI pass**: a Release build's window seen by eye (verified structurally only: dev types absent from the binary); injection end to end on a real Pod; the `list-rejected` strip with a genuinely refused device.
- **Pods page visual treatment** has no mockup ([§12](12-design-reference.md)).
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
