# Field verification record (not yet run)

Hosted Windows and synthetic tests can show that the packaged entry point, TLS, consent and file protocol work under controlled conditions. They cannot establish that a phone's trust installation or save behavior works on real hardware. Physical device checks are deferred, not waived.

Use the [pairing and removal card](pairing-gate.md), the [parity ledger](parity.md), and a released-for-test CI artifact for an exact commit. Use only synthetic samples. Before testing the ZIP, compare its SHA-256 to the checksum from the same GitHub run. Record versions and result only; never copy an invite, address, root key, device name, screenshot of private prompts, filename or user content.

## Completed hosted evidence (not field acceptance)

| Area | Hosted Windows observation |
| --- | --- |
| History and preferences | [Local store checks](https://github.com/martoms/transferio-desktop/actions/runs/50306522002). |
| File engine and real browser | [App-to-browser journey](https://github.com/martoms/transferio-desktop/actions/runs/50308701260): wired to the bundled phone page in real Edge under normal scoped TLS; exact synthetic bytes both ways, prospective consent, approved offset after refresh, explicit reselection and changed-digest refusal. |
| Browser privacy | [Disposable browser fixture](https://github.com/martoms/transferio-desktop/actions/runs/50308239569). The browser only persists theme, not private content; it has not been field-tested against a replacement PC at the same origin. |
| Native workspace/package | [Build and extracted app smoke](https://github.com/martoms/transferio-desktop/actions/runs/50308262991); not tested on a pristine Windows PC with no .NET runtime. |

## Physical field checks

| Group | Required observation | Record |
| --- | --- | --- |
| Clean Windows x64 | Run the downloaded portable executable without a .NET runtime or SDK installed; show the native window and no required network downloads. | Not run |
| Direct offline, WAN and mobile data off | Previously install/cache the supported app shell. Pair with bundled Windows over the same Wi-Fi/hotspot using both QR scans, compare digits and confirm both ways, verify sample file bytes and text both directions, cancel, repeat with full-code import and with denied camera permission. Repeat in supported Android and iOS browsers; verify no Internet connection, no HTTPS warnings and no CA install. Guest-isolated networks or denied local-network access can block the direct path. | Not run |
| Browser LAN: Android / Chrome, WAN off | Valid certificate on clean browser after verified USB provisioning, scan QR or use local address, both participants approve, Unicode text both ways, transfer sample bytes both ways, remove trust and reject future connection. | Not run |
| Browser LAN: iPhone / Safari, WAN off | Verify acceptable USB provisioning, normal TLS with no warning, both directions, acceptance/decline and the actual Safari download behavior. Remove only the Transferio trust anchor and reject another connection. | Not run |
| Negative / recovery on field targets | Cancellation, expiry and competing peer do not transfer content. Exercise opt-in typed code only at the displayed trusted HTTPS address; wrong, expired and unavailable codes are refused without a distinction before two-party verification. Check throttling before lookup. Test live-session resume from approved offsets and explicit source reselection; after moving the IP/port to a different trusted PC, no old draft, file, history payload or credentials become available. Record no-space, network and wrong-adapter failure. | Not run |
| Keyboard and appearance | Keyboard-only join, copy/manual fallback, incoming announcement without unwelcome focus change, theme persistence and Windows High Contrast; mobile portrait reflow and large text. | Not run |

If the physical platform does not support a verified onboarding or save route, say so. No phone/OS permission or firewall policy is claimed to work just because CI passed. Do not change device policy or disable OS protections to turn a failure into a pass. Acceptance of a separately packaged mobile app requires its own field checks as well.
