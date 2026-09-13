# Clipboard

Fast-turnover scratch notes — checklists, to-do lists, quick facts, half-formed
ideas — for a topic you want to pick back up later without digging through the
detailed component `CLAUDE.md` files.

- One file per topic, kebab-case name, `.md` extension (e.g. `winusb-backend.md`).
- No fixed format: first line as an informal title, then whatever notes fit.
- Disposable by design: delete a file once its topic is done or stale. Claude
  won't delete these on its own — ask for it, or delete them yourself.
- Use the `/clipboard` command to list what's here, or to reference one or more
  files (comma-separated) alongside a request in the same prompt.
