## Context
The product is browser-first, with manual verified phone setup and no dependence on a public site. A dedicated Android client may follow after the desktop app is stable; browser access remains supported.

## Goals / Non-Goals
Authenticate the Windows endpoint and both participants before payloads, with the router WAN and mobile data off. No QR-only TLS trust, plaintext or certificate warning bypass, automatic installation, root enrollment, new firewall rules or modifications to device settings from Transferio.

## Decisions
Use a separate per-PC local trust identity. Sign exactly one server-authentication leaf for the selected private IP and discard the in-memory root signing key after issuance; keep only the public root and Windows-protected server leaf identity locally. Only explicitly export the public root certificate. Never export key material, a developer certificate or any system root. The phone owner independently checks the exact DER certificate's full SHA-256 against the fingerprint shown on the trusted desktop and manually installs trust via a verified USB route, or pairing remains unavailable. Use normal browser HTTPS validation. Certificate details, onboarding and removal procedures are in [the physical acceptance guide](../../../docs/pairing-gate.md).

Bind only the manually selected private interface and exact matching IP. Fail closed on untrusted browser, changed network, stale/mismatched identity, invalid invite or incomplete consent. The browser receives bundled assets and no imported dependency from a public site. The server and UI should avoid exposing or logging invite credentials, client payload, keys or network identifiers.

## Risks / Trade-offs
A custom phone root can confer wider trust than this product, depending on platform and apps. Discarding its private signing key bounds issuance but does not automatically remove the trust anchor from the phone. Present consent and removal instructions. DHCP address changes, leaf expiry and a reset require a new verified setup; never switch to HTTP. Windows-only iPhone provisioning cannot be claimed without evidence of a safe verified USB path.

## Open Questions
Record exactly which Android and iPhone/browser versions pass the no-WAN device validation; separately track the iPhone USB onboarding path. Success in Windows CI is not evidence for either phone.
