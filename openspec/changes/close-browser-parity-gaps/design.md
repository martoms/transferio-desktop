## Context
The supported client is the bundled page in a stock browser. The web app's signaling lookup, peer automatic approval and storage are not direct counterparts for this private HTTPS service.

## Decisions
Treat the exact displayed local HTTPS address as the LAN locator. The optional typed code is shown on the PC only when enabled and is entered after opening that trusted address, never instead of the address or root verification. Apply one flat claim rate limit before lookup, with the same outward refusal for wrong, stale or unavailable codes. Expire and revoke the single-use offer and verify consent on both devices. Determine whether an accessible invitation warning/extension is safe; document unavailable features rather than claiming equivalence.

Use real devices to check browser save UI and unavailable file access. A later trusted PC may use the same IP/port. Do not store browser credentials, raw drafts or file bytes in IndexedDB, Web Storage or a persistent cache. A refresh must authenticate the original live session anew for PC-approved state; allow explicit re-entry of a draft and reselection of the original file only after validation. Never reattach to a stale or unrelated session. Completed desktop history remains separate and local.

## Risks / Trade-offs
Apple provisioning may need an existing trusted Mac. Browser reload can drop local handles and volatile content. Neither a hosted smoke test nor a fake browser app confirms physical behavior.
