# 4. Technology

**Inno Setup 6**, one `.iss` script with a preprocessor switch producing both the full and the light installer, so the install logic exists once. Chosen over WiX (MSI) because Inno has a native download page (`CreateDownloadPage`) for the light variant, and everything Auris needs beyond file copying (service registration, ACLs, Event Log source, SCM descriptor) is a handful of `[Run]`/`[Code]` steps either way; MSI's advantages (GPO deployment, transactional repair) do not apply here.

The installer runs elevated (`PrivilegesRequired=admin`) — installing a service needs it once; nothing Auris runs afterwards does ([service §10.7](../service/10-security.md)).
