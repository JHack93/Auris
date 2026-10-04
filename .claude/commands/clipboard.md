---
description: List or reference clipboard notes in docs/clipboard/
argument-hint: [slug1,slug2,... request text]
---

The clipboard (`docs/clipboard/`) holds temporary notes for **open** work only —
checklists, measurement logs, plans for a topic in progress. Decisions and history
live in the chapter files (`docs/root/`, `docs/<component>/`). See
`docs/clipboard/README.md` for the convention. The directory may hold only the README.

Arguments received: `$ARGUMENTS`

## Step 1 — figure out the mode

List the files actually present in `docs/clipboard/` (a real directory read,
not a guess) to know what slugs exist.

- **No arguments given**: browse mode. Show every file's title (its first
  line) and last-modified time, then ask the user which one(s) they want to
  view or act on. Stop here — do not guess a request.
- **Arguments given**: read the leading comma-separated tokens and match each
  one against an existing filename in `docs/clipboard/` (with or without the
  `.md` extension). Keep consuming leading comma-separated tokens only as
  long as they match real files. The first token that doesn't match is where
  the topic list ends — everything from there to the end of `$ARGUMENTS`
  (including that token) is the accompanying request text, not a topic.

If a named topic doesn't match any file, say so plainly and ask instead of
silently ignoring it or inventing a file.

## Step 2 — load the referenced file(s)

Read each matched file in full.

## Step 3 — use them for what they are, not as inert extra text

This is the whole point of referencing them: **why** the user pointed at this
file is part of the request, even when they don't spell it out. Treat the
content according to its shape:

- **A checklist / to-do list** — use it to track what's left; when the
  accompanying request makes progress on an item, say so and offer to update
  the file (check items off, remove done ones) rather than leaving it stale.
- **Notes / background info** — fold it into your reasoning for the request,
  the same way you'd use context the user had just explained in chat.
- **A quick fact or reminder** — just recall it; don't need to restate it back
  at length.

Then carry out the accompanying request text using that context. If there is
no request text (only topic names), present the file's content plainly and
ask what they want done with it — don't invent a task.

## Step 4 — housekeeping (only when it's clearly warranted)

If working through the request makes a clipboard file's topic fully resolved,
say so and offer to close it: write its outcome (decisions, measurements, what
worked and what didn't, with dates) into the owning chapter, move any leftover
open point into that document's open-items chapter, then delete the file. Never
delete a clipboard file without being told to.
