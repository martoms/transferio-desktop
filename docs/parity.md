# Windows parity ledger

Behavior reference: [web baseline a75a70f](https://github.com/martoms/transferio/tree/a75a70f). It is a specification reference, not a source, runtime or deployment dependency. This is a coverage plan, not a list of released features. Transferio remains browser-first; an optional future native Android app will not replace it.

| Area | Desktop behavior and acceptance |
| --- | --- |
| First-use trust | Explicit export of the public per-PC root, independent fingerprint verification over trusted USB, manual phone trust and normal browser HTTPS. No previous visit or Transferio phone app. If the platform cannot verify and install the exact root safely, pairing stays unavailable. |
| Invite and consent | On a selected private LAN, open a QR, copied link or keyboard-entered local address; match peer verification digits; refuse stale, canceled, wrong or reused invites and any third peer. No content before both confirmations. |
| Text | Exchange multiline text and emoji both ways. Preserve drafts, distinguish sent vs delivered and retry without duplication. Select text without clipboard permission. |
| Files | Send either direction using picker/drop, multi-file queue, progress and streaming. Verify length and digest for synthetic files, including interrupted ones. Manual and automatic acceptance apply only to the verified peer; changing preferences must not accept an existing pending item. |
| History | Track counts, arrivals and supported previews. Show or open a saved file only on request. Removing a history item never deletes user files or runs one automatically. |
| Recovery | Reconnect only verified peers; resume from confirmed bytes. Cover refresh, close, storage exhaustion, collisions, disconnect and an explicit reset confirmation. |
| Accessibility | Label controls; preserve visible keyboard focus, screen-reader status, Light/Dark/System themes and copy alternatives. Check real Windows high-contrast and keyboard operation. |
| Packaging and privacy | Run the published ZIP on clean Windows with no SDK. Require no public site or server. Keep addresses, filenames, message contents, invites, keys and graphs out of diagnostics, artifacts and screenshots. |

**Release gates:** [secure pairing and physical testing](pairing-gate.md); [contributor completion procedure](feature-workflow.md). CI success is not evidence of Android/iPhone compatibility.
