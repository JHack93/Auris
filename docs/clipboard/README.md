# Clipboard

Temporary working notes for **open** work only — a checklist, a measurement log or a plan for a topic in progress, kept between sessions. Not a place for decisions or history: those live in the chapter files (`docs/root/`, `docs/<component>/`).

- One file per topic, kebab-case name, `.md` (e.g. `bulk-channel-pause-protocol.md`). First line: an informal title; then a line saying which chapter(s) the topic belongs to.
- **When the topic closes**, its outcome (what was decided, measured, what worked and what didn't, with dates) is written into the owning chapter, its open leftovers into that document's open-items chapter, and the file is deleted. Git history keeps the old text (`git show <commit>:docs/clipboard/<file>`).
- Claude does not delete a clipboard file on its own — it asks first.
- Use `/clipboard` to list the files, or to reference some (comma-separated) alongside a request.

Empty is the normal state: open items live in the open-items chapters (`docs/root/09-open-items.md`, `docs/service/14-open-items.md`, `docs/pod/08-open-product-decisions.md`, `docs/nexus/13-open-items.md`, `docs/setup/10-open-items.md`), which point at a clipboard file while its topic is in progress.
