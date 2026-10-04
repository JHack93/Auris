# 9. Code Signing

**Not signed during beta** — expect SmartScreen "unknown publisher" warnings. Self-signing was rejected: it removes the warning only on machines that trust the certificate, and trusting it turns the private key into a liability on those machines. Target for the public release: **SignPath Foundation** (free for open-source projects; requires the public repo and a CI build, [§8](08-release-pipeline.md)). Nothing done now prevents that switch — signatures are per file, per release.
