# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **Vulnerable transitive package** (build warning NU1903, seen 2026-12-26): `Microsoft.Extensions.Validation` 10.0.0, pulled into Auris Nexus and its tests, has a high-severity advisory ([GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53)). Find which reference brings it, move to a fixed version and rebuild; fix it before the next release.
