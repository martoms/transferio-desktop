## Context
The web version uses Files/Text tabs and counted history; new incoming items open closed History but do not disrupt an already selected tab. Current PC and mobile preview availability differs by file type and browser.

## Decisions
Show pending, transfer-in-progress, complete, declined, failed and download-handoff states without inferring OS save. Count completed items once by ID and preserve selected history section. Use an explicit Copy action and selectable fallback. Render markup as text. Local file preview must use a narrowly supported non-executing viewer; refuse unsupported content. Allow folder reveal where available without disclosing the path.

Support explicit Light and Dark plus initial System, without changing the OS setting. Apply system changes only in System; respect readable high-contrast defaults, reduced motion and visible focus. Desktop history may retain up to one hundred completed text entries and local file references under the current Windows user, as specified by local-history-storage. Do not persist file payloads, unsent drafts, invite secrets or session credentials in history. Warn before clearing unsaved work.

## Risks / Trade-offs
No guarantee that a browser can reveal its download destination or preview native PDFs. If media/PDF or refresh persistence is not supported yet, report that gap rather than opening a received program.
