## Context
There is one verified LAN browser per sharing session. Local filesystem I/O and browser downloads have different confirmation semantics.

## Decisions
Bind metadata, declared length, ID and acceptance state to the original approved session. Treat the name as a display label; choose and contain save paths locally. Write incomplete data to bounded temporary storage and publish the final filename atomically without overwriting existing files. Do not put live invites, identifiers that grant access, filenames or payloads in diagnostics.

Use a per-file 128 MiB maximum, per-pairing declared staging budget of 256 MiB, 16 offers per pairing and upload chunks of at most 1 MiB in the initial implementation. Keep file transfer work separate from text. These are deliberate limits versus the web's quota-based single-file behavior.

For phone-to-PC retry, confirm server-received offsets and allow continuation by the same accepted ID. For PC-to-phone use an authorized browser attachment and HTTP Range where supported. Ordinary browser downloads do not confirm an OS save; do not label that state delivered. Keep phone source files and text drafts in current tab memory only. An IP/port origin can later belong to a different trusted PC. Do not save payloads or credentials in persistent browser storage. After refresh, require authentication to the same live session before showing its approved offsets and explicit reselection/validation of the original local file before resuming. If source/offset validation fails or approval is gone, restart only with fresh consent. No durable resume across desktop/whole-browser close. Completed user saves outlive the app; unsaved or partial staging does not survive trust revocation.

## Risks / Trade-offs
Browser picker/drag-and-drop availability varies and downloads may need temporary storage. Re-evaluate limits before claiming broad large-file parity.
